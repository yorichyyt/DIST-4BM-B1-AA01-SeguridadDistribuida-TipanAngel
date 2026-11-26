using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Usuarios.Api.Data;

var builder = WebApplication.CreateBuilder(args);

var jwtKey = builder.Configuration["Jwt:Key"];
var jwtIssuer = builder.Configuration["Jwt:Issuer"];
var jwtAudience = builder.Configuration["Jwt:Audience"];

if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Length < 32)
{
    throw new InvalidOperationException(
        "Jwt:Key no configurado o demasiado corto. Ejecute 'dotnet user-secrets set \"Jwt:Key\" \"<clave-segura-32-chars>\"' en Usuarios.Api.");
}

if (string.IsNullOrWhiteSpace(builder.Configuration["ServiceAuth:ApiKey"]))
{
    throw new InvalidOperationException(
        "ServiceAuth:ApiKey no configurado. Configurelo mediante User Secrets en Usuarios.Api.");
}

var notificacionesBaseUrl = builder.Configuration["Servicios:NotificacionesApi"]
    ?? throw new InvalidOperationException("Servicios:NotificacionesApi no configurado.");
var timeoutSegundos = builder.Configuration.GetValue<int?>("Servicios:TimeoutSegundos") ?? 5;

builder.Services.AddDbContext<UsuariosDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("UsuariosConexion")));

builder.Services.AddHttpClient("NotificacionesApi", client =>
{
    client.BaseAddress = new Uri(notificacionesBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(timeoutSegundos);
});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ClockSkew = TimeSpan.FromSeconds(15),
            RoleClaimType = ClaimTypes.Role,
            NameClaimType = ClaimTypes.NameIdentifier
        };
    });

builder.Services.AddAuthorization();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
