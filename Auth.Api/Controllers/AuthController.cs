using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Auth.Api.DTOs;
using Auth.Api.Models;
using Auth.Api.Services;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Auth.Api.Controllers;

/// <summary>
/// Controlador principal de autenticación local, Google OIDC, cambio y recuperación de contraseña.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private const string HeaderServicio = "X-Service-Key";
    private const string EsquemaCookieExterna = "ExternalCookie";
    private const string ProveedorGoogle = "Google";

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly JwtTokenService _jwtTokenService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IAuthenticationSchemeProvider _schemeProvider;
    private readonly IConfiguration _config;
    private readonly ILogger<AuthController> _logger;

    private sealed record ResultadoPeticionInterna(bool Exito, int? StatusCode, string? MensajeError, bool EsTimeout);

    private sealed record ResultadoAuthGoogle(
        int StatusCode,
        string? ErrorMensaje,
        ApplicationUser? Usuario = null,
        string? Token = null,
        DateTime? ExpiraEn = null,
        IList<string>? Roles = null);

    public AuthController(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        JwtTokenService jwtTokenService,
        IHttpClientFactory httpClientFactory,
        IAuthenticationSchemeProvider schemeProvider,
        IConfiguration config,
        ILogger<AuthController> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _jwtTokenService = jwtTokenService;
        _httpClientFactory = httpClientFactory;
        _schemeProvider = schemeProvider;
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Registra un nuevo usuario local, crea su perfil en Usuarios.Api (con compensación ante fallo)
    /// y envía el correo de bienvenida mediante Notificaciones.Api.
    /// </summary>
    [HttpPost("registro")]
    [AllowAnonymous]
    public async Task<IActionResult> Registro([FromBody] RegistroDTO dto, CancellationToken ct)
    {
        var correo = dto.Correo.Trim().ToLowerInvariant();
        if (await _userManager.FindByEmailAsync(correo) != null)
        {
            return Conflict(new { mensaje = "Ya existe una cuenta registrada con ese correo." });
        }

        var usuario = new ApplicationUser
        {
            UserName = correo,
            Email = correo,
            NombreCompleto = dto.NombreCompleto.Trim(),
            EstaHabilitado = false,
            ProveedorOrigen = "Local",
            EmailConfirmed = true,
            FechaRegistro = DateTime.UtcNow
        };

        var crearRes = await _userManager.CreateAsync(usuario, dto.Contrasena);
        if (!crearRes.Succeeded)
        {
            return BadRequest(new
            {
                mensaje = "No se pudo registrar el usuario.",
                errores = crearRes.Errors.Select(e => e.Description)
            });
        }

        var rolRes = await _userManager.AddToRoleAsync(usuario, "Cliente");
        if (!rolRes.Succeeded)
        {
            await _userManager.DeleteAsync(usuario);
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                mensaje = "No se pudo asignar el rol inicial al usuario."
            });
        }

        var resPerfil = await EnviarPeticionInternaAsync("UsuariosApi", "api/usuarios/interno", new CrearPerfilInternoDTO
        {
            UsuarioId = usuario.Id,
            NombreCompleto = usuario.NombreCompleto,
            Correo = correo,
            Telefono = dto.Telefono,
            Direccion = dto.Direccion
        }, ct);

        if (!resPerfil.Exito)
        {
            await _userManager.DeleteAsync(usuario);
            return StatusCode(
                resPerfil.EsTimeout ? StatusCodes.Status408RequestTimeout : StatusCodes.Status503ServiceUnavailable,
                new
                {
                    mensaje = resPerfil.EsTimeout
                        ? "Tiempo de espera agotado al crear el perfil en Usuarios.Api. Registro revertido."
                        : "Servicio de perfiles no disponible. Registro revertido sin cuenta activa."
                });
        }

        usuario.EstaHabilitado = true;
        await _userManager.UpdateAsync(usuario);

        var resBienvenida = await EnviarPeticionInternaAsync("NotificacionesApi", "api/notificaciones/bienvenida", new NotificarBienvenidaDTO
        {
            UsuarioId = usuario.Id,
            Destinatario = correo,
            NombreCompleto = usuario.NombreCompleto
        }, ct);

        return StatusCode(StatusCodes.Status201Created, new
        {
            mensaje = "Usuario registrado correctamente.",
            usuarioId = usuario.Id,
            correo = usuario.Email,
            rol = "Cliente",
            estaHabilitado = usuario.EstaHabilitado,
            correoBienvenidaEnviado = resBienvenida.Exito
        });
    }

    /// <summary>
    /// Autentica un usuario local mediante contraseña PBKDF2, control de lockout y estado habilitado,
    /// devolviendo un JWT firmado.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginDTO dto)
    {
        var correo = dto.Correo.Trim().ToLowerInvariant();
        var usuario = await _userManager.FindByEmailAsync(correo);

        if (usuario == null)
        {
            return Unauthorized(new { mensaje = "Credenciales inválidas." });
        }

        var check = await _signInManager.CheckPasswordSignInAsync(usuario, dto.Contrasena, lockoutOnFailure: true);

        if (check.IsLockedOut)
        {
            return StatusCode(StatusCodes.Status423Locked, new
            {
                mensaje = "Cuenta bloqueada temporalmente por múltiples intentos fallidos. Intente más tarde."
            });
        }

        if (!check.Succeeded)
        {
            return Unauthorized(new { mensaje = "Credenciales inválidas." });
        }

        if (!usuario.EstaHabilitado)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                mensaje = "La cuenta se encuentra deshabilitada. Contacte al administrador."
            });
        }

        var roles = await _userManager.GetRolesAsync(usuario);
        var (token, expiraEn) = _jwtTokenService.GenerarToken(usuario, roles);

        return Ok(new
        {
            token,
            expiraEn,
            usuario = new
            {
                usuario.Id,
                correo = usuario.Email,
                usuario.NombreCompleto,
                usuario.ProveedorOrigen,
                roles
            }
        });
    }

    /// <summary>
    /// Cambia la contraseña del usuario autenticado exigiendo validación de la contraseña actual.
    /// </summary>
    [HttpPost("cambiar-contrasena")]
    [Authorize]
    public async Task<IActionResult> CambiarContrasena([FromBody] CambiarContrasenaDTO dto)
    {
        var usuarioId = ObtenerUsuarioIdActual();
        if (string.IsNullOrWhiteSpace(usuarioId))
        {
            return Unauthorized(new { mensaje = "Token inválido." });
        }

        var usuario = await _userManager.FindByIdAsync(usuarioId);
        if (usuario == null || !usuario.EstaHabilitado)
        {
            return Unauthorized(new { mensaje = "Usuario no válido o deshabilitado." });
        }

        if (string.IsNullOrEmpty(usuario.PasswordHash))
        {
            return BadRequest(new
            {
                mensaje = "Las cuentas vinculadas exclusivamente con Google no poseen contraseña local."
            });
        }

        var res = await _userManager.ChangePasswordAsync(usuario, dto.ContrasenaActual, dto.NuevaContrasena);
        if (!res.Succeeded)
        {
            return BadRequest(new
            {
                mensaje = "No se pudo cambiar la contraseña. Verifique su contraseña actual y los requisitos de seguridad.",
                errores = res.Errors.Select(e => e.Description)
            });
        }

        return Ok(new { mensaje = "Contraseña actualizada correctamente." });
    }

    /// <summary>
    /// Genera un token temporal de un solo uso para recuperación de contraseña
    /// y lo envía por Notificaciones.Api sin exponer nunca el token ni el enlace en respuesta o logs.
    /// </summary>
    [HttpPost("olvide-contrasena")]
    [AllowAnonymous]
    public async Task<IActionResult> OlvideContrasena([FromBody] OlvideContrasenaDTO dto, CancellationToken ct)
    {
        const string mensajeGenerico = "Si el correo existe en el sistema y es elegible, se enviará un enlace temporal de recuperación.";

        var correo = dto.Correo.Trim().ToLowerInvariant();
        var usuario = await _userManager.FindByEmailAsync(correo);

        if (usuario == null || !usuario.EstaHabilitado || string.IsNullOrEmpty(usuario.PasswordHash))
        {
            return Ok(new { mensaje = mensajeGenerico });
        }

        var tokenPlano = await _userManager.GeneratePasswordResetTokenAsync(usuario);
        var tokenCodificado = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(tokenPlano));
        var enlace = $"{Request.Scheme}://{Request.Host}/restablecer.html?correo={Uri.EscapeDataString(usuario.Email!)}&token={Uri.EscapeDataString(tokenCodificado)}";

        var resNotificacion = await EnviarPeticionInternaAsync("NotificacionesApi", "api/notificaciones/recuperacion", new NotificarRecuperacionDTO
        {
            UsuarioId = usuario.Id,
            Destinatario = usuario.Email!,
            EnlaceRecuperacion = enlace
        }, ct);

        if (!resNotificacion.Exito)
        {
            return StatusCode(
                resNotificacion.EsTimeout ? StatusCodes.Status408RequestTimeout : StatusCodes.Status503ServiceUnavailable,
                new
                {
                    mensaje = resNotificacion.EsTimeout
                        ? "Tiempo de espera agotado al contactar al servicio de notificaciones."
                        : "El servicio de notificaciones no está disponible en este momento. Intente más tarde."
                });
        }

        return Ok(new { mensaje = mensajeGenerico });
    }

    /// <summary>
    /// Valida y consume el token temporal de un solo uso para establecer una nueva contraseña.
    /// </summary>
    [HttpPost("restablecer-contrasena")]
    [AllowAnonymous]
    public async Task<IActionResult> RestablecerContrasena([FromBody] RestablecerContrasenaDTO dto)
    {
        var correo = dto.Correo.Trim().ToLowerInvariant();
        var usuario = await _userManager.FindByEmailAsync(correo);

        string tokenPlano;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(dto.Token.Trim());
            tokenPlano = Encoding.UTF8.GetString(bytes);
        }
        catch (FormatException)
        {
            return BadRequest(new { mensaje = "El token de recuperación es inválido o está mal formado." });
        }

        if (usuario == null || !usuario.EstaHabilitado)
        {
            return BadRequest(new { mensaje = "El enlace de recuperación es inválido o ha expirado." });
        }

        var res = await _userManager.ResetPasswordAsync(usuario, tokenPlano, dto.NuevaContrasena);
        if (!res.Succeeded)
        {
            return BadRequest(new
            {
                mensaje = "El token es inválido, ya fue utilizado o expiró, o la contraseña no cumple los requisitos.",
                errores = res.Errors.Select(e => e.Description)
            });
        }

        if (await _userManager.IsLockedOutAsync(usuario))
        {
            await _userManager.SetLockoutEndDateAsync(usuario, null);
        }

        return Ok(new { mensaje = "Contraseña restablecida correctamente. Ya puede iniciar sesión." });
    }

    /// <summary>
    /// Inicia el flujo de autenticación externa OpenID Connect contra Google.
    /// </summary>
    [HttpGet("google-login")]
    [AllowAnonymous]
    public async Task<IActionResult> GoogleLogin([FromQuery] string? formato = null)
    {
        var esquema = await _schemeProvider.GetSchemeAsync(ProveedorGoogle);
        if (esquema == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                mensaje = "La autenticación con Google OIDC no está configurada. Defina Google:ClientId y Google:ClientSecret en User Secrets."
            });
        }

        var redirectUrl = Url.Action(nameof(GoogleCallback), new { formato });
        var props = new AuthenticationProperties { RedirectUri = redirectUrl };
        return Challenge(props, ProveedorGoogle);
    }

    /// <summary>
    /// Callback de Google OIDC: valida identidad externa por proveedor y sub, crea o recupera usuario Cliente
    /// y devuelve el JWT local.
    /// </summary>
    [HttpGet("google-callback")]
    [AllowAnonymous]
    public async Task<IActionResult> GoogleCallback([FromQuery] string? formato = null, CancellationToken ct = default)
    {
        var authResult = await HttpContext.AuthenticateAsync(EsquemaCookieExterna);
        await HttpContext.SignOutAsync(EsquemaCookieExterna);

        if (!authResult.Succeeded || authResult.Principal == null)
        {
            return ResponderGoogleCallback(formato, StatusCodes.Status401Unauthorized, "Autenticación con Google cancelada o inválida.");
        }

        var principal = authResult.Principal;
        var subject = principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var email = principal.FindFirstValue("email") ?? principal.FindFirstValue(ClaimTypes.Email);
        var emailVerifiedRaw = principal.FindFirstValue("email_verified");
        var emailVerified = bool.TryParse(emailVerifiedRaw, out var parsedVerified) && parsedVerified;
        var nombre = principal.FindFirstValue("name") ?? principal.FindFirstValue(ClaimTypes.Name) ?? email ?? "Usuario Google";

        var resultado = await ProcesarLoginGoogleAsync(subject, email, emailVerified, nombre, ct);
        if (resultado.StatusCode != StatusCodes.Status200OK)
        {
            return ResponderGoogleCallback(formato, resultado.StatusCode, resultado.ErrorMensaje ?? "Error de autenticación con Google.");
        }

        if (string.Equals(formato, "json", StringComparison.OrdinalIgnoreCase) ||
            Request.Headers.Accept.Any(a => a?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true))
        {
            return Ok(new
            {
                token = resultado.Token,
                expiraEn = resultado.ExpiraEn,
                usuario = new
                {
                    resultado.Usuario!.Id,
                    correo = resultado.Usuario.Email,
                    resultado.Usuario.NombreCompleto,
                    resultado.Usuario.ProveedorOrigen,
                    roles = resultado.Roles
                }
            });
        }

        var fragment = $"token={Uri.EscapeDataString(resultado.Token!)}&correo={Uri.EscapeDataString(resultado.Usuario!.Email!)}";
        return Redirect($"/index.html#{fragment}");
    }

    /// <summary>
    /// Valida un Google ID Token enviado directamente por clientes API o pruebas automatizadas.
    /// Rechaza cualquier token inválido o manipulado.
    /// </summary>
    [HttpPost("google-token")]
    [AllowAnonymous]
    public async Task<IActionResult> ValidarGoogleToken([FromBody] GoogleTokenDTO dto, CancellationToken ct)
    {
        GoogleJsonWebSignature.Payload payload;
        try
        {
            var settings = new GoogleJsonWebSignature.ValidationSettings();
            var clientId = _config["Google:ClientId"];
            if (!string.IsNullOrWhiteSpace(clientId))
            {
                settings.Audience = new[] { clientId };
            }

            payload = await GoogleJsonWebSignature.ValidateAsync(dto.IdToken, settings);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Rechazo de Google ID Token inválido ({TipoError}).", ex.GetType().Name);
            return Unauthorized(new { mensaje = "Token de Google inválido o expirado." });
        }

        var resultado = await ProcesarLoginGoogleAsync(
            payload.Subject,
            payload.Email,
            payload.EmailVerified,
            string.IsNullOrWhiteSpace(payload.Name) ? payload.Email : payload.Name,
            ct);

        if (resultado.StatusCode != StatusCodes.Status200OK)
        {
            return StatusCode(resultado.StatusCode, new { mensaje = resultado.ErrorMensaje });
        }

        return Ok(new
        {
            token = resultado.Token,
            expiraEn = resultado.ExpiraEn,
            usuario = new
            {
                resultado.Usuario!.Id,
                correo = resultado.Usuario.Email,
                resultado.Usuario.NombreCompleto,
                resultado.Usuario.ProveedorOrigen,
                roles = resultado.Roles
            }
        });
    }

    private async Task<ResultadoAuthGoogle> ProcesarLoginGoogleAsync(
        string? subject,
        string? email,
        bool emailVerified,
        string nombreCompleto,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email) || !emailVerified)
        {
            return new ResultadoAuthGoogle(
                StatusCodes.Status401Unauthorized,
                "La cuenta de Google no proporcionó un identificador válido con correo verificado.");
        }

        var correoNormalizado = email.Trim().ToLowerInvariant();
        var usuario = await _userManager.FindByLoginAsync(ProveedorGoogle, subject);

        if (usuario != null)
        {
            if (!usuario.EstaHabilitado)
            {
                return new ResultadoAuthGoogle(
                    StatusCodes.Status403Forbidden,
                    "La cuenta vinculada se encuentra deshabilitada.");
            }

            var rolesExistentes = await _userManager.GetRolesAsync(usuario);
            var (jwtExistente, expExistente) = _jwtTokenService.GenerarToken(usuario, rolesExistentes);
            return new ResultadoAuthGoogle(StatusCodes.Status200OK, null, usuario, jwtExistente, expExistente, rolesExistentes);
        }

        var usuarioPorCorreo = await _userManager.FindByEmailAsync(correoNormalizado);
        if (usuarioPorCorreo != null)
        {
            // Regla de seguridad OIDC: nunca fusionar silenciosamente una cuenta local preexistente solo por coincidencia de correo.
            return new ResultadoAuthGoogle(
                StatusCodes.Status409Conflict,
                "Ya existe una cuenta registrada con este correo. Por seguridad no se vincula automáticamente sin autorización explícita.");
        }

        var nuevoUsuario = new ApplicationUser
        {
            UserName = correoNormalizado,
            Email = correoNormalizado,
            NombreCompleto = string.IsNullOrWhiteSpace(nombreCompleto) ? correoNormalizado : nombreCompleto.Trim(),
            EmailConfirmed = true,
            EstaHabilitado = false,
            ProveedorOrigen = ProveedorGoogle,
            FechaRegistro = DateTime.UtcNow
        };

        var createRes = await _userManager.CreateAsync(nuevoUsuario);
        if (!createRes.Succeeded)
        {
            return new ResultadoAuthGoogle(StatusCodes.Status400BadRequest, "No se pudo crear el usuario federado.");
        }

        var roleRes = await _userManager.AddToRoleAsync(nuevoUsuario, "Cliente");
        var loginRes = await _userManager.AddLoginAsync(nuevoUsuario, new UserLoginInfo(ProveedorGoogle, subject, ProveedorGoogle));

        if (!roleRes.Succeeded || !loginRes.Succeeded)
        {
            await _userManager.DeleteAsync(nuevoUsuario);
            return new ResultadoAuthGoogle(StatusCodes.Status500InternalServerError, "Error al vincular la identidad de Google.");
        }

        var resPerfil = await EnviarPeticionInternaAsync("UsuariosApi", "api/usuarios/interno", new CrearPerfilInternoDTO
        {
            UsuarioId = nuevoUsuario.Id,
            NombreCompleto = nuevoUsuario.NombreCompleto,
            Correo = correoNormalizado
        }, ct);

        if (!resPerfil.Exito)
        {
            await _userManager.DeleteAsync(nuevoUsuario);
            return new ResultadoAuthGoogle(
                resPerfil.EsTimeout ? StatusCodes.Status408RequestTimeout : StatusCodes.Status503ServiceUnavailable,
                "No se pudo crear el perfil en Usuarios.Api al autenticar con Google.");
        }

        nuevoUsuario.EstaHabilitado = true;
        await _userManager.UpdateAsync(nuevoUsuario);

        await EnviarPeticionInternaAsync("NotificacionesApi", "api/notificaciones/bienvenida", new NotificarBienvenidaDTO
        {
            UsuarioId = nuevoUsuario.Id,
            Destinatario = correoNormalizado,
            NombreCompleto = nuevoUsuario.NombreCompleto
        }, ct);

        var roles = await _userManager.GetRolesAsync(nuevoUsuario);
        var (token, expiraEn) = _jwtTokenService.GenerarToken(nuevoUsuario, roles);
        return new ResultadoAuthGoogle(StatusCodes.Status200OK, null, nuevoUsuario, token, expiraEn, roles);
    }

    private IActionResult ResponderGoogleCallback(string? formato, int statusCode, string mensaje)
    {
        if (string.Equals(formato, "json", StringComparison.OrdinalIgnoreCase) ||
            Request.Headers.Accept.Any(a => a?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true))
        {
            return StatusCode(statusCode, new { mensaje });
        }

        return Redirect($"/index.html#error={Uri.EscapeDataString(mensaje)}");
    }

    private async Task<ResultadoPeticionInterna> EnviarPeticionInternaAsync<TPayload>(
        string nombreCliente,
        string rutaRelativa,
        TPayload payload,
        CancellationToken ct)
    {
        var serviceKey = _config["ServiceAuth:ApiKey"];
        if (string.IsNullOrWhiteSpace(serviceKey))
        {
            return new ResultadoPeticionInterna(false, StatusCodes.Status500InternalServerError, "Clave de servicio no configurada.", false);
        }

        try
        {
            var cliente = _httpClientFactory.CreateClient(nombreCliente);
            using var request = new HttpRequestMessage(HttpMethod.Post, rutaRelativa);
            request.Headers.Add(HeaderServicio, serviceKey);
            request.Content = JsonContent.Create(payload);

            using var response = await cliente.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new ResultadoPeticionInterna(false, (int)response.StatusCode, "Error en servicio interno.", false);
            }

            return new ResultadoPeticionInterna(true, (int)response.StatusCode, null, false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Timeout de HttpClient al llamar a {Servicio} ({Ruta}).", nombreCliente, rutaRelativa);
            return new ResultadoPeticionInterna(false, StatusCodes.Status408RequestTimeout, "Tiempo de espera agotado.", true);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("Error de conexión al llamar a {Servicio} ({Ruta}): {Tipo}.", nombreCliente, rutaRelativa, ex.GetType().Name);
            return new ResultadoPeticionInterna(false, StatusCodes.Status503ServiceUnavailable, "Servicio interno no disponible.", false);
        }
    }

    private string? ObtenerUsuarioIdActual() =>
        User.FindFirstValue(ClaimTypes.NameIdentifier) ??
        User.FindFirstValue(JwtRegisteredClaimNames.Sub);
}
