using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Notificaciones.Api.Security;

/// <summary>
/// Protege endpoints internos entre APIs validando el encabezado X-Service-Key.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class ServiceKeyAttribute : Attribute, IAsyncActionFilter
{
    public const string HeaderName = "X-Service-Key";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var config = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var expectedKey = config["ServiceAuth:ApiKey"];

        if (string.IsNullOrWhiteSpace(expectedKey))
        {
            context.Result = new ObjectResult(new { mensaje = "Clave de servicio interno no configurada." })
            {
                StatusCode = StatusCodes.Status500InternalServerError
            };
            return;
        }

        if (!context.HttpContext.Request.Headers.TryGetValue(HeaderName, out var receivedKey))
        {
            context.Result = new UnauthorizedObjectResult(new { mensaje = "Acceso denegado: falta credencial de servicio." });
            return;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(expectedKey);
        var receivedBytes = Encoding.UTF8.GetBytes(receivedKey.ToString());

        if (expectedBytes.Length != receivedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, receivedBytes))
        {
            context.Result = new UnauthorizedObjectResult(new { mensaje = "Acceso denegado: credencial de servicio inválida." });
            return;
        }

        await next();
    }
}
