using Auth.Api.Models;
using Microsoft.AspNetCore.Identity;

namespace Auth.Api.Data;

/// <summary>
/// Inicializa los roles base del sistema y la cuenta administradora semilla desde User Secrets.
/// </summary>
public static class DbSeeder
{
    public static readonly string[] RolesBase = ["Cliente", "Administrador"];

    public static async Task InicializarRolesYAdminAsync(IServiceProvider services)
    {
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var config = services.GetRequiredService<IConfiguration>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("DbSeeder");

        foreach (var rol in RolesBase)
        {
            if (!await roleManager.RoleExistsAsync(rol))
            {
                await roleManager.CreateAsync(new IdentityRole(rol));
            }
        }

        var adminEmail = config["AdminSeed:Email"];
        var adminPassword = config["AdminSeed:Password"];
        var adminNombre = config["AdminSeed:NombreCompleto"] ?? "Administrador Principal";

        if (string.IsNullOrWhiteSpace(adminEmail) || string.IsNullOrWhiteSpace(adminPassword))
        {
            logger.LogWarning("AdminSeed no configurado en User Secrets; omitiendo siembra de administrador inicial.");
            return;
        }

        var emailNormalizado = adminEmail.Trim().ToLowerInvariant();
        var adminExistente = await userManager.FindByEmailAsync(emailNormalizado);

        if (adminExistente == null)
        {
            var nuevoAdmin = new ApplicationUser
            {
                UserName = emailNormalizado,
                Email = emailNormalizado,
                NombreCompleto = adminNombre,
                EmailConfirmed = true,
                EstaHabilitado = true,
                ProveedorOrigen = "Local",
                FechaRegistro = DateTime.UtcNow
            };

            var createResult = await userManager.CreateAsync(nuevoAdmin, adminPassword);
            if (!createResult.Succeeded)
            {
                var errores = string.Join("; ", createResult.Errors.Select(e => e.Description));
                logger.LogError("No se pudo crear el administrador inicial: {Errores}", errores);
                return;
            }

            await userManager.AddToRoleAsync(nuevoAdmin, "Administrador");
            logger.LogInformation("Administrador inicial sembrado correctamente.");
        }
        else if (!await userManager.IsInRoleAsync(adminExistente, "Administrador"))
        {
            await userManager.AddToRoleAsync(adminExistente, "Administrador");
        }
    }
}
