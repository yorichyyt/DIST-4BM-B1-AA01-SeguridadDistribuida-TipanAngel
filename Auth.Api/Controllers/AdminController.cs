using Auth.Api.Data;
using Auth.Api.DTOs;
using Auth.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Auth.Api.Controllers;

/// <summary>
/// Endpoints administrativos para gestionar roles y habilitación de usuarios en AuthDB.
/// Protege contra deshabilitación o degradación del último administrador activo.
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize(Roles = "Administrador")]
public class AdminController : ControllerBase
{
    private readonly UserManager<ApplicationUser> _userManager;

    public AdminController(UserManager<ApplicationUser> userManager)
    {
        _userManager = userManager;
    }

    /// <summary>
    /// Lista todas las cuentas registradas con su rol, proveedor, estado habilitado y bloqueo.
    /// </summary>
    [HttpGet("usuarios")]
    public async Task<IActionResult> ListarUsuarios(CancellationToken ct)
    {
        var usuarios = await _userManager.Users
            .AsNoTracking()
            .OrderByDescending(u => u.FechaRegistro)
            .ToListAsync(ct);

        var resultado = new List<object>(usuarios.Count);
        foreach (var usuario in usuarios)
        {
            var roles = await _userManager.GetRolesAsync(usuario);
            resultado.Add(new
            {
                usuario.Id,
                correo = usuario.Email,
                usuario.NombreCompleto,
                usuario.EstaHabilitado,
                usuario.ProveedorOrigen,
                estaBloqueado = usuario.LockoutEnd.HasValue && usuario.LockoutEnd.Value > DateTimeOffset.UtcNow,
                usuario.FechaRegistro,
                roles
            });
        }

        return Ok(resultado);
    }

    /// <summary>
    /// Cambia el rol de un usuario entre Cliente y Administrador.
    /// </summary>
    [HttpPut("usuarios/{id}/rol")]
    public async Task<IActionResult> CambiarRol(string id, [FromBody] CambiarRolDTO dto)
    {
        var rolDestino = DbSeeder.RolesBase.FirstOrDefault(r =>
            string.Equals(r, dto.Rol.Trim(), StringComparison.OrdinalIgnoreCase));

        if (rolDestino == null)
        {
            return BadRequest(new { mensaje = "Rol inválido. Valores permitidos: Cliente, Administrador." });
        }

        var usuario = await _userManager.FindByIdAsync(id);
        if (usuario == null)
        {
            return NotFound(new { mensaje = "Usuario no encontrado." });
        }

        var rolesActuales = await _userManager.GetRolesAsync(usuario);
        var esAdminActual = rolesActuales.Contains("Administrador", StringComparer.OrdinalIgnoreCase);

        if (esAdminActual && rolDestino != "Administrador" && usuario.EstaHabilitado)
        {
            if (await EsUltimoAdminActivoAsync(usuario))
            {
                return Conflict(new
                {
                    mensaje = "Operación rechazada: no se puede quitar el rol al último administrador activo del sistema."
                });
            }
        }

        if (rolesActuales.Count > 0)
        {
            var removeRes = await _userManager.RemoveFromRolesAsync(usuario, rolesActuales);
            if (!removeRes.Succeeded)
            {
                return StatusCode(StatusCodes.Status500InternalServerError, new { mensaje = "No se pudieron remover los roles actuales." });
            }
        }

        var addRes = await _userManager.AddToRoleAsync(usuario, rolDestino);
        if (!addRes.Succeeded)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { mensaje = "No se pudo asignar el nuevo rol." });
        }

        await _userManager.UpdateSecurityStampAsync(usuario);

        return Ok(new
        {
            mensaje = "Rol actualizado correctamente.",
            usuarioId = usuario.Id,
            rol = rolDestino
        });
    }

    /// <summary>
    /// Habilita o deshabilita una cuenta de usuario, impidiendo deshabilitar al último administrador activo.
    /// </summary>
    [HttpPut("usuarios/{id}/estado")]
    public async Task<IActionResult> CambiarEstado(string id, [FromBody] CambiarEstadoDTO dto)
    {
        var usuario = await _userManager.FindByIdAsync(id);
        if (usuario == null)
        {
            return NotFound(new { mensaje = "Usuario no encontrado." });
        }

        if (!dto.Habilitado && usuario.EstaHabilitado && await _userManager.IsInRoleAsync(usuario, "Administrador"))
        {
            if (await EsUltimoAdminActivoAsync(usuario))
            {
                return Conflict(new
                {
                    mensaje = "Operación rechazada: no se puede deshabilitar al último administrador activo del sistema."
                });
            }
        }

        usuario.EstaHabilitado = dto.Habilitado;
        var updateRes = await _userManager.UpdateAsync(usuario);
        if (!updateRes.Succeeded)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { mensaje = "No se pudo actualizar el estado del usuario." });
        }

        await _userManager.UpdateSecurityStampAsync(usuario);

        return Ok(new
        {
            mensaje = dto.Habilitado ? "Usuario habilitado correctamente." : "Usuario deshabilitado correctamente.",
            usuarioId = usuario.Id,
            estaHabilitado = usuario.EstaHabilitado
        });
    }

    private async Task<bool> EsUltimoAdminActivoAsync(ApplicationUser usuario)
    {
        var admins = await _userManager.GetUsersInRoleAsync("Administrador");
        var adminsActivos = admins.Where(a => a.EstaHabilitado).ToList();
        return adminsActivos.Count <= 1 && adminsActivos.Any(a => a.Id == usuario.Id);
    }
}
