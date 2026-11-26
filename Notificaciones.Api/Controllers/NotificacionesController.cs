using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Notificaciones.Api.Data;
using Notificaciones.Api.DTOs;
using Notificaciones.Api.Security;
using Notificaciones.Api.Services;

namespace Notificaciones.Api.Controllers;

/// <summary>
/// Endpoints internos de envío de correos (protegidos por X-Service-Key)
/// y consulta administrativa de historial de envíos (protegida por JWT Administrador).
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class NotificacionesController : ControllerBase
{
    private readonly EmailService _emailService;
    private readonly NotificacionesDbContext _db;

    public NotificacionesController(EmailService emailService, NotificacionesDbContext db)
    {
        _emailService = emailService;
        _db = db;
    }

    /// <summary>
    /// Envía el correo de bienvenida tras completar un registro local o por Google.
    /// </summary>
    [HttpPost("bienvenida")]
    [Security.ServiceKey]
    public async Task<IActionResult> EnviarBienvenida([FromBody] NotificarBienvenidaDTO dto, CancellationToken ct)
    {
        var nombreSeguro = WebUtility.HtmlEncode(dto.NombreCompleto);
        var cuerpo = $"""
            <h2>Bienvenido al Sistema de Seguridad Distribuida</h2>
            <p>Hola <strong>{nombreSeguro}</strong>, tu cuenta ha sido registrada y activada correctamente.</p>
            <p>Ya puedes iniciar sesión con tus credenciales o proveedor vinculado.</p>
            """;

        return await ProcesarEnvioAsync(
            dto.UsuarioId,
            dto.Destinatario,
            "Bienvenida",
            "Bienvenido al sistema",
            cuerpo,
            ct);
    }

    /// <summary>
    /// Envía el correo con enlace temporal de recuperación de contraseña.
    /// El enlace y token nunca se almacenan en base de datos ni se devuelven en la respuesta.
    /// </summary>
    [HttpPost("recuperacion")]
    [Security.ServiceKey]
    public async Task<IActionResult> EnviarRecuperacion([FromBody] NotificarRecuperacionDTO dto, CancellationToken ct)
    {
        if (!Uri.TryCreate(dto.EnlaceRecuperacion, UriKind.Absolute, out var enlaceValido) ||
            (enlaceValido.Scheme != Uri.UriSchemeHttp && enlaceValido.Scheme != Uri.UriSchemeHttps))
        {
            return BadRequest(new { mensaje = "El enlace de recuperación proporcionado no es válido." });
        }

        var enlaceSeguro = WebUtility.HtmlEncode(enlaceValido.AbsoluteUri);
        var cuerpo = $"""
            <h2>Recuperación de contraseña</h2>
            <p>Se recibió una solicitud para restablecer tu contraseña.</p>
            <p>Este enlace es temporal y de un solo uso (expira en 15 minutos):</p>
            <p><a href="{enlaceSeguro}">Restablecer mi contraseña</a></p>
            <p>Si no solicitaste este cambio, puedes ignorar este mensaje.</p>
            """;

        return await ProcesarEnvioAsync(
            dto.UsuarioId,
            dto.Destinatario,
            "Recuperacion",
            "Recuperación de contraseña",
            cuerpo,
            ct);
    }

    /// <summary>
    /// Notifica al usuario cuando su perfil ha sido actualizado en Usuarios.Api.
    /// </summary>
    [HttpPost("perfil-actualizado")]
    [Security.ServiceKey]
    public async Task<IActionResult> EnviarPerfilActualizado([FromBody] NotificarPerfilActualizadoDTO dto, CancellationToken ct)
    {
        var nombreSeguro = WebUtility.HtmlEncode(dto.NombreCompleto);
        var cuerpo = $"""
            <h2>Actualización de perfil</h2>
            <p>Hola <strong>{nombreSeguro}</strong>, los datos de tu perfil han sido actualizados correctamente.</p>
            <p>Si no reconoces esta acción, cambia tu contraseña inmediatamente.</p>
            """;

        return await ProcesarEnvioAsync(
            dto.UsuarioId,
            dto.Destinatario,
            "PerfilActualizado",
            "Tu perfil fue actualizado",
            cuerpo,
            ct);
    }

    /// <summary>
    /// Lista el historial sanitizado de envíos de correo solo para Administradores.
    /// </summary>
    [HttpGet]
    [Authorize(Roles = "Administrador")]
    public async Task<IActionResult> ListarEnvios([FromQuery] int limite = 100, CancellationToken ct = default)
    {
        var cantidad = Math.Clamp(limite, 1, 500);

        var envios = await _db.EnviosCorreo
            .AsNoTracking()
            .OrderByDescending(e => e.FechaRegistro)
            .Take(cantidad)
            .Select(e => new
            {
                e.Id,
                e.UsuarioId,
                e.Destinatario,
                e.TipoNotificacion,
                e.Asunto,
                e.Estado,
                e.DetalleError,
                e.FechaRegistro
            })
            .ToListAsync(ct);

        return Ok(envios);
    }

    private async Task<IActionResult> ProcesarEnvioAsync(
        string? usuarioId,
        string destinatario,
        string tipo,
        string asunto,
        string cuerpoHtml,
        CancellationToken ct)
    {
        var resultado = await _emailService.EnviarCorreoAsync(usuarioId, destinatario, tipo, asunto, cuerpoHtml, ct);

        if (!resultado.Exito)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                mensaje = "No fue posible enviar la notificación por correo en este momento.",
                registroId = resultado.RegistroId,
                estado = resultado.Estado,
                detalle = resultado.DetalleError
            });
        }

        return Ok(new
        {
            mensaje = "Notificación enviada correctamente.",
            registroId = resultado.RegistroId,
            estado = resultado.Estado
        });
    }
}
