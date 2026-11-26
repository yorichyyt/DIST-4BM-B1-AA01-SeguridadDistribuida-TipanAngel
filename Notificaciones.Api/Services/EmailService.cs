using System.Text.RegularExpressions;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using MimeKit.Text;
using Notificaciones.Api.Data;
using Notificaciones.Api.Models;

namespace Notificaciones.Api.Services;

/// <summary>
/// Resultado sanitizado de un intento de envío de correo.
/// </summary>
public sealed record ResultadoEnvioCorreo(bool Exito, int RegistroId, string Estado, string? DetalleError);

/// <summary>
/// Servicio encargado de enviar correos reales vía SMTP (MailKit)
/// y registrar el estado de cada envío en NotificacionesDB sin exponer secretos ni tokens.
/// </summary>
public partial class EmailService
{
    private readonly NotificacionesDbContext _db;
    private readonly IConfiguration _config;
    private readonly ILogger<EmailService> _logger;

    public EmailService(
        NotificacionesDbContext db,
        IConfiguration config,
        ILogger<EmailService> logger)
    {
        _db = db;
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Envía un correo electrónico por SMTP y persiste el resultado sanitizado en EnviosCorreo.
    /// </summary>
    public async Task<ResultadoEnvioCorreo> EnviarCorreoAsync(
        string? usuarioId,
        string destinatario,
        string tipoNotificacion,
        string asunto,
        string cuerpoHtml,
        CancellationToken ct = default)
    {
        var registro = new EnvioCorreo
        {
            UsuarioId = usuarioId,
            Destinatario = destinatario,
            TipoNotificacion = tipoNotificacion,
            Asunto = asunto,
            Estado = "Pendiente",
            FechaRegistro = DateTime.UtcNow
        };

        var host = _config["Smtp:Host"];
        var port = _config.GetValue<int?>("Smtp:Port") ?? 587;
        var usarSsl = _config.GetValue<bool?>("Smtp:UsarSsl") ?? true;
        var remitenteNombre = _config["Smtp:RemitenteNombre"] ?? "Sistema Seguridad Distribuida";
        var remitenteCorreo = _config["Smtp:RemitenteCorreo"];
        var usuarioSmtp = _config["Smtp:Usuario"];
        var contrasenaSmtp = _config["Smtp:Contrasena"];

        if (string.IsNullOrWhiteSpace(host) ||
            string.IsNullOrWhiteSpace(remitenteCorreo) ||
            string.IsNullOrWhiteSpace(usuarioSmtp) ||
            string.IsNullOrWhiteSpace(contrasenaSmtp))
        {
            registro.Estado = "Fallido";
            registro.DetalleError = "Configuración SMTP incompleta. Defina Smtp:RemitenteCorreo, Smtp:Usuario y Smtp:Contrasena en User Secrets.";

            _db.EnviosCorreo.Add(registro);
            await _db.SaveChangesAsync(CancellationToken.None);

            _logger.LogWarning(
                "Intento de notificación {Tipo} hacia {Destinatario} abortado por configuración SMTP incompleta (RegistroId={Id}).",
                tipoNotificacion, destinatario, registro.Id);

            return new ResultadoEnvioCorreo(false, registro.Id, registro.Estado, registro.DetalleError);
        }

        try
        {
            var mensaje = new MimeMessage();
            mensaje.From.Add(new MailboxAddress(remitenteNombre, remitenteCorreo));
            mensaje.To.Add(MailboxAddress.Parse(destinatario));
            mensaje.Subject = asunto;
            mensaje.Body = new TextPart(TextFormat.Html) { Text = cuerpoHtml };

            using var cliente = new SmtpClient();
            cliente.Timeout = 15000;

            var socketOption = port == 465
                ? SecureSocketOptions.SslOnConnect
                : (usarSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto);

            await cliente.ConnectAsync(host, port, socketOption, ct);
            await cliente.AuthenticateAsync(usuarioSmtp, contrasenaSmtp, ct);
            await cliente.SendAsync(new SmtpSendRequest(mensaje), ct);
            await cliente.DisconnectAsync(true, ct);

            registro.Estado = "Enviado";
            registro.DetalleError = null;
        }
        catch (OperationCanceledException)
        {
            registro.Estado = "Fallido";
            registro.DetalleError = "Operación SMTP cancelada o tiempo de espera agotado.";
            _logger.LogWarning(
                "Notificación {Tipo} hacia {Destinatario} cancelada o por timeout.",
                tipoNotificacion, destinatario);
        }
        catch (Exception ex)
        {
            registro.Estado = "Fallido";
            registro.DetalleError = SanitizarDetalleError(ex);
            _logger.LogError(
                "Error SMTP al enviar notificación {Tipo} hacia {Destinatario}: {Detalle}",
                tipoNotificacion, destinatario, registro.DetalleError);
        }

        _db.EnviosCorreo.Add(registro);
        await _db.SaveChangesAsync(CancellationToken.None);

        return new ResultadoEnvioCorreo(
            registro.Estado == "Enviado",
            registro.Id,
            registro.Estado,
            registro.DetalleError);
    }

    private static string SanitizarDetalleError(Exception ex)
    {
        // Elimina posibles URLs o parámetros de token del mensaje técnico antes de persistir o loguear.
        var mensaje = Regex.Replace(ex.Message, @"https?://\S+", "[url-omitida]", RegexOptions.IgnoreCase);
        if (mensaje.Length > 450)
        {
            mensaje = mensaje[..450];
        }

        return $"{ex.GetType().Name}: {mensaje}";
    }
}
