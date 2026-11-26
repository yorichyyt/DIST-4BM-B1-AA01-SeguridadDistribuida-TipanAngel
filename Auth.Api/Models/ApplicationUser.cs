using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;

namespace Auth.Api.Models;

public class ApplicationUser : IdentityUser
{
    [Required]
    [StringLength(150)]
    public string NombreCompleto { get; set; } = string.Empty;

    public bool EstaHabilitado { get; set; } = false;

    [StringLength(30)]
    public string ProveedorOrigen { get; set; } = "Local";

    public DateTime FechaRegistro { get; set; } = DateTime.UtcNow;
}
