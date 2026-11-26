using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Notificaciones.Api.Models;

/// <summary>
/// Registro persistente de intentos de envío de correo.
/// Nunca almacena tokens de recuperación ni contraseñas.
/// </summary>
[Table("EnviosCorreo")]
public class EnvioCorreo
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    [StringLength(450)]
    public string? UsuarioId { get; set; }

    [Required]
    [StringLength(150)]
    public string Destinatario { get; set; } = string.Empty;

    [Required]
    [StringLength(50)]
    public string TipoNotificacion { get; set; } = string.Empty;

    [Required]
    [StringLength(200)]
    public string Asunto { get; set; } = string.Empty;

    [Required]
    [StringLength(30)]
    public string Estado { get; set; } = string.Empty;

    [StringLength(500)]
    public string? DetalleError { get; set; }

    public DateTime FechaRegistro { get; set; } = DateTime.UtcNow;
}
