using System.ComponentModel.DataAnnotations;

namespace Auth.Api.DTOs;

public class RegistroDTO
{
    [Required(ErrorMessage = "El nombre es obligatorio.")]
    [StringLength(150, MinimumLength = 2)]
    public string NombreCompleto { get; set; } = string.Empty;

    [Required(ErrorMessage = "El correo es obligatorio.")]
    [EmailAddress(ErrorMessage = "Formato de correo inválido.")]
    public string Correo { get; set; } = string.Empty;

    [Required(ErrorMessage = "La contraseña es obligatoria.")]
    [MinLength(8, ErrorMessage = "La contraseña debe tener al menos 8 caracteres.")]
    public string Contrasena { get; set; } = string.Empty;

    [Required(ErrorMessage = "La confirmación de contraseña es obligatoria.")]
    [Compare(nameof(Contrasena), ErrorMessage = "Las contraseñas no coinciden.")]
    public string ConfirmarContrasena { get; set; } = string.Empty;

    [StringLength(20)]
    public string? Telefono { get; set; }

    [StringLength(200)]
    public string? Direccion { get; set; }
}

public class LoginDTO
{
    [Required]
    [EmailAddress]
    public string Correo { get; set; } = string.Empty;

    [Required]
    public string Contrasena { get; set; } = string.Empty;
}

public class CambiarContrasenaDTO
{
    [Required]
    public string ContrasenaActual { get; set; } = string.Empty;

    [Required]
    [MinLength(8)]
    public string NuevaContrasena { get; set; } = string.Empty;

    [Required]
    [Compare(nameof(NuevaContrasena), ErrorMessage = "Las contraseñas no coinciden.")]
    public string ConfirmarNuevaContrasena { get; set; } = string.Empty;
}

public class OlvideContrasenaDTO
{
    [Required]
    [EmailAddress]
    public string Correo { get; set; } = string.Empty;
}

public class RestablecerContrasenaDTO
{
    [Required]
    [EmailAddress]
    public string Correo { get; set; } = string.Empty;

    [Required]
    public string Token { get; set; } = string.Empty;

    [Required]
    [MinLength(8)]
    public string NuevaContrasena { get; set; } = string.Empty;

    [Required]
    [Compare(nameof(NuevaContrasena), ErrorMessage = "Las contraseñas no coinciden.")]
    public string ConfirmarContrasena { get; set; } = string.Empty;
}

public class GoogleTokenDTO
{
    [Required]
    public string IdToken { get; set; } = string.Empty;
}

public class CambiarRolDTO
{
    [Required]
    public string Rol { get; set; } = string.Empty;
}

public class CambiarEstadoDTO
{
    public bool Habilitado { get; set; }
}

public class CrearPerfilInternoDTO
{
    public string UsuarioId { get; set; } = string.Empty;
    public string NombreCompleto { get; set; } = string.Empty;
    public string Correo { get; set; } = string.Empty;
    public string? Telefono { get; set; }
    public string? Direccion { get; set; }
}

public class NotificarBienvenidaDTO
{
    public string? UsuarioId { get; set; }
    public string Destinatario { get; set; } = string.Empty;
    public string NombreCompleto { get; set; } = string.Empty;
}

public class NotificarRecuperacionDTO
{
    public string? UsuarioId { get; set; }
    public string Destinatario { get; set; } = string.Empty;
    public string EnlaceRecuperacion { get; set; } = string.Empty;
}
