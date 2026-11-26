using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Usuarios.Api.Data;
using Usuarios.Api.DTOs;
using Usuarios.Api.Models;
using Usuarios.Api.Security;

namespace Usuarios.Api.Controllers;

/// <summary>
/// Gestiona los perfiles de usuario en UsuariosDB con autorización por JWT, rol y propiedad.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class UsuariosController : ControllerBase
{
    private readonly UsuariosDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<UsuariosController> _logger;

    public UsuariosController(
        UsuariosDbContext db,
        IHttpClientFactory httpClientFactory,
        IConfiguration config,
        ILogger<UsuariosController> logger)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Crea el perfil de un usuario desde Auth.Api (protegido por X-Service-Key).
    /// </summary>
    [HttpPost("interno")]
    [Security.ServiceKey]
    public async Task<IActionResult> CrearPerfilInterno([FromBody] CrearPerfilInternoDTO dto, CancellationToken ct)
    {
        var correoNormalizado = dto.Correo.Trim().ToLowerInvariant();

        var existentePorUsuario = await _db.Perfiles
            .FirstOrDefaultAsync(p => p.UsuarioId == dto.UsuarioId, ct);

        if (existentePorUsuario != null)
        {
            return Ok(ProyectarPerfil(existentePorUsuario));
        }

        var correoEnUso = await _db.Perfiles
            .AnyAsync(p => p.Correo == correoNormalizado && p.UsuarioId != dto.UsuarioId, ct);

        if (correoEnUso)
        {
            return Conflict(new { mensaje = "Ya existe un perfil asociado a este correo." });
        }

        var perfil = new PerfilUsuario
        {
            UsuarioId = dto.UsuarioId,
            NombreCompleto = dto.NombreCompleto.Trim(),
            Correo = correoNormalizado,
            Telefono = string.IsNullOrWhiteSpace(dto.Telefono) ? null : dto.Telefono.Trim(),
            Direccion = string.IsNullOrWhiteSpace(dto.Direccion) ? null : dto.Direccion.Trim(),
            FechaCreacion = DateTime.UtcNow
        };

        _db.Perfiles.Add(perfil);
        await _db.SaveChangesAsync(ct);

        return StatusCode(StatusCodes.Status201Created, ProyectarPerfil(perfil));
    }

    /// <summary>
    /// Obtiene el perfil del usuario autenticado según el JWT.
    /// </summary>
    [HttpGet("mi-perfil")]
    [Authorize]
    public async Task<IActionResult> ObtenerMiPerfil(CancellationToken ct)
    {
        var usuarioId = ObtenerUsuarioIdActual();
        if (string.IsNullOrWhiteSpace(usuarioId))
        {
            return Unauthorized(new { mensaje = "Token inválido: no contiene identificador de usuario." });
        }

        var perfil = await _db.Perfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UsuarioId == usuarioId, ct);

        if (perfil == null)
        {
            return NotFound(new { mensaje = "Perfil de usuario no encontrado." });
        }

        return Ok(ProyectarPerfil(perfil));
    }

    /// <summary>
    /// Actualiza los datos editables del perfil del usuario autenticado
    /// y envía una notificación opcional por cambio de perfil.
    /// </summary>
    [HttpPut("mi-perfil")]
    [Authorize]
    public async Task<IActionResult> ActualizarMiPerfil([FromBody] ActualizarPerfilDTO dto, CancellationToken ct)
    {
        var usuarioId = ObtenerUsuarioIdActual();
        if (string.IsNullOrWhiteSpace(usuarioId))
        {
            return Unauthorized(new { mensaje = "Token inválido: no contiene identificador de usuario." });
        }

        var perfil = await _db.Perfiles
            .FirstOrDefaultAsync(p => p.UsuarioId == usuarioId, ct);

        if (perfil == null)
        {
            return NotFound(new { mensaje = "Perfil de usuario no encontrado." });
        }

        perfil.NombreCompleto = dto.NombreCompleto.Trim();
        perfil.Telefono = string.IsNullOrWhiteSpace(dto.Telefono) ? null : dto.Telefono.Trim();
        perfil.Direccion = string.IsNullOrWhiteSpace(dto.Direccion) ? null : dto.Direccion.Trim();
        perfil.FechaActualizacion = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        var notificacionEnviada = await IntentarNotificarPerfilActualizadoAsync(perfil, ct);

        return Ok(new
        {
            mensaje = "Perfil actualizado correctamente.",
            notificacionEnviada,
            perfil = ProyectarPerfil(perfil)
        });
    }

    /// <summary>
    /// Obtiene el perfil de un usuario específico; solo accesible por el propietario o por un Administrador.
    /// </summary>
    [HttpGet("{usuarioId}")]
    [Authorize]
    public async Task<IActionResult> ObtenerPorUsuarioId(string usuarioId, CancellationToken ct)
    {
        var usuarioActualId = ObtenerUsuarioIdActual();
        var esAdmin = User.IsInRole("Administrador");

        if (!esAdmin && !string.Equals(usuarioActualId, usuarioId, StringComparison.Ordinal))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                mensaje = "No tiene permiso para acceder al perfil de otro usuario."
            });
        }

        var perfil = await _db.Perfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UsuarioId == usuarioId, ct);

        if (perfil == null)
        {
            return NotFound(new { mensaje = "Perfil de usuario no encontrado." });
        }

        return Ok(ProyectarPerfil(perfil));
    }

    /// <summary>
    /// Lista todos los perfiles registrados; exclusivo para Administradores.
    /// </summary>
    [HttpGet]
    [Authorize(Roles = "Administrador")]
    public async Task<IActionResult> ListarTodos(CancellationToken ct)
    {
        var perfiles = await _db.Perfiles
            .AsNoTracking()
            .OrderByDescending(p => p.FechaCreacion)
            .Select(p => new
            {
                p.Id,
                p.UsuarioId,
                p.NombreCompleto,
                p.Correo,
                p.Telefono,
                p.Direccion,
                p.FechaCreacion,
                p.FechaActualizacion
            })
            .ToListAsync(ct);

        return Ok(perfiles);
    }

    private string? ObtenerUsuarioIdActual() =>
        User.FindFirstValue(ClaimTypes.NameIdentifier) ??
        User.FindFirstValue(JwtRegisteredClaimNames.Sub);

    private static object ProyectarPerfil(PerfilUsuario p) => new
    {
        p.Id,
        p.UsuarioId,
        p.NombreCompleto,
        p.Correo,
        p.Telefono,
        p.Direccion,
        p.FechaCreacion,
        p.FechaActualizacion
    };

    private async Task<bool> IntentarNotificarPerfilActualizadoAsync(PerfilUsuario perfil, CancellationToken ct)
    {
        var serviceKey = _config["ServiceAuth:ApiKey"];
        if (string.IsNullOrWhiteSpace(serviceKey))
        {
            return false;
        }

        try
        {
            var cliente = _httpClientFactory.CreateClient("NotificacionesApi");
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/notificaciones/perfil-actualizado");
            request.Headers.Add(Security.ServiceKeyAttribute.HeaderName, serviceKey);
            request.Content = JsonContent.Create(new NotificarPerfilActualizadoDTO
            {
                UsuarioId = perfil.UsuarioId,
                Destinatario = perfil.Correo,
                NombreCompleto = perfil.NombreCompleto
            });

            using var response = await cliente.SendAsync(request, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(
                "No se pudo notificar actualización de perfil para usuario {UsuarioId} ({TipoError}).",
                perfil.UsuarioId,
                ex.GetType().Name);
            return false;
        }
    }
}
