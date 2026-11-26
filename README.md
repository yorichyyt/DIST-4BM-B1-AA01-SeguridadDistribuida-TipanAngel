# AA01 - Sistema Distribuido de Autenticación y Seguridad

**Asignatura:** Desarrollo de Software - 4to B Matutino (`4BM`)  
**Estudiante:** Angel Tipan  
**Repositorio:** `DIST-4BM-B1-AA01-SeguridadDistribuida-TipanAngel`  
**Stack:** .NET 10 (`ASP.NET Core Web API`), Entity Framework Core, SQL Server (`.\SQLEXPRESS02`), ASP.NET Core Identity (PBKDF2), JWT Bearer, Google OpenID Connect (OIDC), MailKit (SMTP real: Resend / Gmail).

---

## 1. Arquitectura General y Diagrama

El sistema se compone de **tres APIs REST independientes**, cada una con su propio `DbContext` y base de datos aislada en SQL Server. No existen llaves foráneas entre bases de datos ni acceso directo de una API a la base de datos de otra; únicamente comparten el identificador `UsuarioId`.

```mermaid
flowchart LR
    Cliente["Cliente / Navegador / Postman"]
    Google["Google OIDC (accounts.google.com)"]
    Auth["Auth.Api (https://localhost:7101)"]
    Usuarios["Usuarios.Api (https://localhost:7102)"]
    Notif["Notificaciones.Api (https://localhost:7103)"]
    SMTP["Servidor SMTP (Resend / Gmail :587)"]

    AuthDB[("AuthDB")]
    UsuariosDB[("UsuariosDB")]
    NotifDB[("NotificacionesDB")]

    Cliente -- "JWT / Login / Registro / Reset" --> Auth
    Cliente <-- "OIDC (openid email profile)" --> Google
    Auth <-- "Callback /signin-google & ID Token" --> Google
    Cliente -- "JWT Bearer [Authorize]" --> Usuarios
    Cliente -- "JWT Admin [Authorize]" --> Notif

    Auth -- "HTTP POST + X-Service-Key" --> Usuarios
    Auth -- "HTTP POST + X-Service-Key" --> Notif
    Usuarios -- "HTTP POST + X-Service-Key (opcional)" --> Notif
    Notif -- "MailKit STARTTLS" --> SMTP

    Auth --- AuthDB
    Usuarios --- UsuariosDB
    Notif --- NotifDB
```

---

## 2. Servicios y Bases de Datos

| API | Puerto HTTPS / HTTP | Base de Datos | Responsabilidad |
|---|---|---|---|
| `Auth.Api` | `7101` / `5101` | `AuthDB` | Identidad (Identity + PBKDF2), lockout por intentos fallidos (3 intentos / 5 min), emisión de JWT, Google OIDC (`openid`, `email`, `profile`), tokens de recuperación (15 min / un solo uso) y administración de usuarios/roles (`Cliente`, `Administrador`). |
| `Usuarios.Api` | `7102` / `5102` | `UsuariosDB` | Gestión de perfiles (`Perfiles`), creación interna con `X-Service-Key`, lectura/edición del propio perfil y control de propiedad/rol (`401`/`403`). |
| `Notificaciones.Api` | `7103` / `5103` | `NotificacionesDB` | Envío real de correos vía SMTP (MailKit con Resend o Gmail) y registro sanitizado en `EnviosCorreo` sin guardar nunca contraseñas, tokens ni enlaces de recuperación. |

---

## 3. Flujos de Negocio Implementados

### Flujo 1: Registro de Usuario Local
- **API iniciadora:** `Auth.Api` (`POST /api/auth/registro`, anónimo)
- **DTO entrada:** `RegistroDTO` (`nombreCompleto`, `correo`, `contrasena`, `confirmarContrasena`, `telefono?`, `direccion?`)
- **APIs receptoras:**
  1. `Usuarios.Api` (`POST /api/usuarios/interno`, header `X-Service-Key`, DTO `CrearPerfilInternoDTO`)
  2. `Notificaciones.Api` (`POST /api/notificaciones/bienvenida`, header `X-Service-Key`, DTO `NotificarBienvenidaDTO`)
- **Respuesta esperada:** `201 Created` con `{ mensaje, usuarioId, correo, rol: "Cliente", estaHabilitado: true, correoBienvenidaEnviado }`.
- **Manejo de errores y compensación:** El usuario se crea inicialmente con `EstaHabilitado = false`. Si `Usuarios.Api` falla o excede el `Timeout` del `HttpClient`, `Auth.Api` ejecuta compensación eliminando el usuario en `AuthDB` y responde `503 Service Unavailable` o `408 Request Timeout`. Nunca deja cuentas activas sin perfil.

### Flujo 2: Login Local y Emisión de JWT
- **Endpoint:** `Auth.Api` (`POST /api/auth/login`, anónimo)
- **DTO entrada:** `LoginDTO` (`correo`, `contrasena`)
- **Respuesta esperada:** `200 OK` con `{ token, expiraEn, usuario: { id, correo, nombreCompleto, proveedorOrigen, roles } }`.
- **Errores:**
  - `401 Unauthorized`: credenciales inválidas (mensaje genérico).
  - `423 Locked`: cuenta bloqueada tras 3 intentos fallidos consecutivos.
  - `403 Forbidden`: cuenta deshabilitada por el administrador (verificada después de comprobar contraseña para evitar enumeración).

### Flujo 3: Recuperación y Cambio de Contraseña
- **Cambio autenticado (`[Authorize]`):** `Auth.Api` (`POST /api/auth/cambiar-contrasena`, `CambiarContrasenaDTO`). Valida contraseña actual y rechaza (`400 BadRequest`) si es incorrecta o si la cuenta es exclusivamente Google.
- **Solicitud de recuperación (`POST /api/auth/olvide-contrasena`, `OlvideContrasenaDTO`):** Genera token de Identity (vigencia 15 min, un solo uso mediante rotación de `SecurityStamp`), lo codifica Base64Url en el enlace `restablecer.html?correo=...&token=...` y llama a `Notificaciones.Api` (`POST /api/notificaciones/recuperacion`).
  - Devuelve mensaje genérico `200 OK` sin confirmar existencia del correo.
  - Si `Notificaciones.Api` falla o excede timeout: devuelve `503` o `408` **sin exponer nunca el token ni el enlace** en la respuesta ni en logs ni en `NotificacionesDB`.
- **Restablecimiento (`POST /api/auth/restablecer-contrasena`, `RestablecerContrasenaDTO`):** Consume el token temporal. Al utilizarse una vez, el mismo token deja de ser válido y cualquier reutilización devuelve `400 BadRequest`.

### Flujo 4: Autorización por JWT y Rol en `Usuarios.Api` y `Notificaciones.Api`
- **Perfil propio:** `GET /api/usuarios/mi-perfil` y `PUT /api/usuarios/mi-perfil` (`[Authorize]`). Validan `JwtBearer` contra `Issuer`, `Audience`, firma HMAC-SHA256 y expiración (`401` si falta, es inválido o expiró).
- **Perfil ajeno:** `GET /api/usuarios/{usuarioId}` (`[Authorize]`) exige coincidencia con el `sub`/`NameIdentifier` del JWT o rol `Administrador`; caso contrario responde `403 Forbidden`.
- **Rutas administrativas:**
  - `GET /api/usuarios` (`Usuarios.Api`, `[Authorize(Roles = "Administrador")]`)
  - `GET /api/notificaciones` (`Notificaciones.Api`, `[Authorize(Roles = "Administrador")]`)
  - `GET /api/admin/usuarios`, `PUT /api/admin/usuarios/{id}/rol`, `PUT /api/admin/usuarios/{id}/estado` (`Auth.Api`, `[Authorize(Roles = "Administrador")]`). Impiden deshabilitar o degradar al último administrador activo (`409 Conflict`).

### Flujo 5: Login con Google (OIDC / OAuth2)
- **Navegador:** `GET /api/auth/google-login` -> Google (`openid`, `email`, `profile`) -> `GET /signin-google` -> `GET /api/auth/google-callback` -> redirige a `/index.html#token=...`.
- **API / Token directo:** `POST /api/auth/google-token` (`GoogleTokenDTO`) valida firma y `Audience` mediante `GoogleJsonWebSignature.ValidateAsync`.
- **Reglas de vinculación:** Busca primero por proveedor `"Google"` + `Subject` (`sub`) en `AspNetUserLogins`. Exige `email_verified = true`. Si existe previamente una cuenta local con el mismo correo sin vínculo Google, rechaza con `409 Conflict` para evitar fusiones silenciosas no autorizadas. En primer ingreso crea cuenta con rol `Cliente`, perfil en `Usuarios.Api` y emite JWT local.

### Flujo 6: Consulta / Edición de Perfil y Notificación Opcional
- **Iniciadora:** `Usuarios.Api` (`PUT /api/usuarios/mi-perfil`, `ActualizarPerfilDTO`)
- **Receptora:** `Notificaciones.Api` (`POST /api/notificaciones/perfil-actualizado`, header `X-Service-Key`)
- **Manejo de errores:** Si `Notificaciones.Api` falla o hay timeout, la actualización en `UsuariosDB` se conserva y la respuesta indica `notificacionEnviada: false` sin exponer detalles internos.

### Tratamiento de Timeout y Caída de Servicios (Sección 8)
- `Auth.Api` y `Usuarios.Api` configuran `IHttpClientFactory` en `Program.cs` con `BaseAddress` y `Timeout` explícito (`Servicios:TimeoutSegundos`, por defecto `5` segundos).
- Cuando la petición HTTP interna excede el timeout del `HttpClient` (`TaskCanceledException` sin cancelación del cliente externo), se devuelve `408 Request Timeout`.
- Cuando el servicio receptor no está disponible (`HttpRequestException`) o falla al procesar, se devuelve `503 Service Unavailable`. No se simulan códigos `502`/`504` artificiales al no existir proxy o API Gateway.

---

## 4. Seguridad y Gestión de Secretos (User Secrets)

Este repositorio **no contiene secretos en `appsettings.json` ni en archivos versionados**. Antes de ejecutar los servicios, configure los secretos en cada proyecto con `dotnet user-secrets`.

> **Importante:** Use el mismo `Jwt:Key` (mínimo 32 caracteres) y el mismo `ServiceAuth:ApiKey` en los tres proyectos.

```powershell
# 1. Auth.Api
cd Auth.Api
dotnet user-secrets set "Jwt:Key" "REEMPLAZAR_CLAVE_JWT_COMPARTIDA_DE_AL_MENOS_32_CHARS"
dotnet user-secrets set "ServiceAuth:ApiKey" "REEMPLAZAR_SERVICE_KEY_COMPARTIDA"
dotnet user-secrets set "AdminSeed:Email" "admin@seguridad.local"
dotnet user-secrets set "AdminSeed:Password" "REEMPLAZAR_PASSWORD_ADMIN_SEGURA"
dotnet user-secrets set "Google:ClientId" "TU_GOOGLE_CLIENT_ID"
dotnet user-secrets set "Google:ClientSecret" "TU_GOOGLE_CLIENT_SECRET"

# 2. Usuarios.Api
cd ..\Usuarios.Api
dotnet user-secrets set "Jwt:Key" "REEMPLAZAR_CLAVE_JWT_COMPARTIDA_DE_AL_MENOS_32_CHARS"
dotnet user-secrets set "ServiceAuth:ApiKey" "REEMPLAZAR_SERVICE_KEY_COMPARTIDA"

# 3. Notificaciones.Api
cd ..\Notificaciones.Api
dotnet user-secrets set "Jwt:Key" "REEMPLAZAR_CLAVE_JWT_COMPARTIDA_DE_AL_MENOS_32_CHARS"
dotnet user-secrets set "ServiceAuth:ApiKey" "REEMPLAZAR_SERVICE_KEY_COMPARTIDA"

# Opción A SMTP recomendada en desarrollo (Resend, no requiere dominio ni 2FA en Gmail):
dotnet user-secrets set "Smtp:Host" "smtp.resend.com"
dotnet user-secrets set "Smtp:Port" "587"
dotnet user-secrets set "Smtp:RemitenteCorreo" "onboarding@resend.dev"
dotnet user-secrets set "Smtp:Usuario" "resend"
dotnet user-secrets set "Smtp:Contrasena" "TU_API_KEY_DE_RESEND"

# Opción B SMTP (Gmail con Contraseña de Aplicación):
# dotnet user-secrets set "Smtp:Host" "smtp.gmail.com"
# dotnet user-secrets set "Smtp:Port" "587"
# dotnet user-secrets set "Smtp:RemitenteCorreo" "tu-correo@gmail.com"
# dotnet user-secrets set "Smtp:Usuario" "tu-correo@gmail.com"
# dotnet user-secrets set "Smtp:Contrasena" "TU_CONTRASENA_DE_APLICACION_GMAIL_16_LETRAS"
```

### Configuración en Google Cloud Console (para Login con Google)
1. En Google Cloud Console -> **Google Auth Platform / APIs y servicios -> Clientes -> Crear ID de cliente OAuth** (Aplicación web).
2. En **Orígenes autorizados de JavaScript** agregue: `https://localhost:7101`
3. En **URI de redireccionamiento autorizados** agregue exactamente:  
   `https://localhost:7101/signin-google`
4. Configure **Público** (*Externo*) y **Acceso a los datos** con los scopes `openid`, `email`, `profile`, añadiendo su correo en **Usuarios de prueba** mientras la app esté en modo Testing.
5. Guarde `ClientId` y `ClientSecret` en `User Secrets` de `Auth.Api` como se indicó arriba.

### Configuración de Correo Real SMTP (Resend o Gmail)
- **Con Resend (sin dominio propio para pruebas hacia su correo registrado):** cree una API Key en `https://resend.com/api-keys`, use `smtp.resend.com` (puerto `587`, usuario `resend`, remitente `onboarding@resend.dev`) y envíe correos reales de prueba al correo registrado en su cuenta de Resend.
- **Con Gmail:** requiere activar Verificación en 2 pasos en Google, generar una Contraseña de aplicación de 16 caracteres y asignarla en `Smtp:Contrasena`.

---

## 5. Migraciones EF Core y Ejecución

```powershell
# (Opcional, una sola vez) Confiar en el certificado HTTPS de desarrollo local
dotnet dev-certs https --trust

# Aplicar migraciones a las 3 bases de datos independientes en SQL Server
dotnet ef database update --project Auth.Api
dotnet ef database update --project Usuarios.Api
dotnet ef database update --project Notificaciones.Api

# También se incluyen scripts SQL idempotentes generados en:
# scripts/AuthDB.sql, scripts/UsuariosDB.sql, scripts/NotificacionesDB.sql
```

Ejecute cada API en una terminal separada (en orden recomendado `Notificaciones.Api`, `Usuarios.Api`, `Auth.Api`):

```powershell
dotnet run --project Notificaciones.Api --launch-profile https
dotnet run --project Usuarios.Api --launch-profile https
dotnet run --project Auth.Api --launch-profile https
```

Interfaces mínimas en `Auth.Api`:
- Login con Google: `https://localhost:7101/index.html`
- Restablecer contraseña: `https://localhost:7101/restablecer.html`
- Swagger: `https://localhost:7101/swagger`, `https://localhost:7102/swagger`, `https://localhost:7103/swagger`

---

## 6. Colección de Pruebas (Postman) y Datos Ficticios

Importe en Postman los archivos incluidos en `Postman/`:
- `Postman/AA01_SeguridadDistribuida.postman_collection.json`
- `Postman/AA01_Local.postman_environment.json`

Contiene los 16 casos de prueba requeridos (sin secretos incluidos).

**Datos ficticios de referencia para pruebas locales:**
- **Cliente ficticio (entorno Postman):** `cliente.prueba@seguridad.local` / `ClienteSegura123!`
- **Administrador semilla (`DbSeeder`):** el correo y contraseña definidos en `User Secrets` bajo `AdminSeed:Email` y `AdminSeed:Password` (por ejemplo, `admin@seguridad.local`).
- *(Si Postman reporta certificado autofirmado en `localhost`, desactive temporalmente **Settings -> General -> SSL certificate verification** o ejecute `dotnet dev-certs https --trust`).*
