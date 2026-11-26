using System.ComponentModel.DataAnnotations;

namespace Notificaciones.Api.DTOs;

public class NotificarBienvenidaDTO
{
    [StringLength(450)]
    public string? UsuarioId { get; set; }

    [Required]
    [EmailAddress]
    public string Destinatario { get; set; } = string.Empty;

    [Required]
    [StringLength(150)]
    public string NombreCompleto { get; set; } = string.Empty;
}

public class NotificarRecuperacionDTO
{
    [StringLength(450)]
    public string? UsuarioId { get; set; }

    [Required]
    [EmailAddress]
    public string Destinatario { get; set; } = string.Empty;

    [Required]
    public string EnlaceRecuperacion { get; set; } = string.Empty;
}

public class NotificarPerfilActualizadoDTO
{
    [StringLength(450)]
    public string? UsuarioId { get; set; }

    [Required]
    [EmailAddress]
    public string Destinatario { get; set; } = string.Empty;

    [Required]
    [StringLength(150)]
    public string NombreCompleto { get; set; } = string.Empty;
}
