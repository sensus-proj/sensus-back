using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Amazon.SimpleSystemsManagement;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Sensus.Api.Endpoints;
using Sensus.Api.Extensions;
using Sensus.Api.Middlewares;
using Sensus.Api.Services;
using Sensus.Application;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Common.Moderation;
using Sensus.Application.Friends.Queries.GetFriendsActivity;
using Sensus.Application.Offers.Notifications;
using Sensus.Application.Users.Commands.NotificationLocation;
using Sensus.Application.Users.Common;
using Sensus.Domain.Enums;
using Sensus.Domain.Repositories;
using Sensus.Infrastructure;
using Sensus.Infrastructure.Authentication;
using Sensus.Infrastructure.Migration;
using Sensus.Infrastructure.Persistence.Mongo;
using Sensus.Infrastructure.Persistence.Mongo.Repositories;
using Sensus.Infrastructure.Services;

var builder = WebApplication.CreateBuilder(args);

// Carga opcional de configuración local privada (ignorada en Git) para credenciales de MongoDB Atlas y llaves locales
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();

// Secretos de producción desde SSM Parameter Store (Principio VIII, regla 5). Va al final: tiene la mayor prioridad.
builder.Configuration.AddSensusSecretStore(Environment.GetEnvironmentVariable(SecretsConfigurationExtensions.PrefixVariable));

// El secreto JWT nunca se versiona (AGENTS.md §8). Solo en Development y Testing se genera uno local cuando
// no está configurado. En Lambda su ausencia detiene el arranque (fail-closed): un secreto derivable del código
// permitiría a cualquiera fabricar tokens válidos.
var configuredSecret = builder.Configuration["JwtSettings:Secret"];
var isLambdaRuntime = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME"));
if (string.IsNullOrWhiteSpace(configuredSecret) && (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")))
{
    var seedBytes = Encoding.UTF8.GetBytes($"Sensus.JwtKey.Deterministic.{builder.Environment.EnvironmentName}");
    configuredSecret = Convert.ToBase64String(SHA384.HashData(seedBytes));
    builder.Configuration["JwtSettings:Secret"] = configuredSecret;
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["JwtSettings:Secret"] = configuredSecret
    });
}

// Spec 023 (FR-023-02): la clave HMAC de entrega nunca se versiona. Solo en Development y Testing se deriva una
// clave determinista para pruebas locales. En producción, si falta, la emisión de URLs falla cerrada (503) sin
// tumbar el arranque.
var configuredMediaDeliveryKey = builder.Configuration["MediaDelivery:SigningKey"];
if (string.IsNullOrWhiteSpace(configuredMediaDeliveryKey)
    && (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")))
{
    var mediaKeySeed = Encoding.UTF8.GetBytes($"Sensus.MediaDelivery.Deterministic.{builder.Environment.EnvironmentName}");
    configuredMediaDeliveryKey = Convert.ToBase64String(SHA256.HashData(mediaKeySeed));
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["MediaDelivery:SigningKey"] = configuredMediaDeliveryKey
    });
}

// 1. Capa de Aplicación
builder.Services.AddApplication();

// 2. Capa de Infraestructura (BCrypt, JWT, MongoDB Atlas)
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<ICommunityActivityReader, MongoCommunityActivityReader>();
builder.Services.AddScoped<IOfferLikeRepository, MongoOfferLikeRepository>();
builder.Services.AddScoped<IStoreReviewRepository, MongoStoreReviewRepository>();
builder.Services.AddScoped<ReviewTextModeration>();
builder.Services.AddScoped<IModerationEvidenceStore>(services =>
{
    var http = services.GetRequiredService<IHttpContextAccessor>();
    return new MongoModerationEvidenceStore(services.GetRequiredService<MongoDbContext>(), () =>
        Guid.TryParse(http.HttpContext?.Items[CorrelationIdMiddleware.ItemKey] as string, out var identifier)
            ? identifier.ToString("D")
            : System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("D"));
});
builder.Services.AddScoped<IClaimPushNotifier, ClaimPushNotifier>();
builder.Services.AddScoped<ILowStockAlertNotifier, LowStockAlertNotifier>();
builder.Services.AddScoped<IClaimPushReceiptStore, MongoClaimPushReceiptStore>();
builder.Services.AddScoped<INearbyOfferNotifier, NearbyOfferNotifier>();
builder.Services.AddOptions<NearbyOfferAlertSettings>()
    .BindConfiguration(NearbyOfferAlertSettings.SectionName)
    .Validate(s => s.TimeoutSeconds is >= 1 and <= 10, "NearbyOfferAlerts:TimeoutSeconds must be between 1 and 10.")
    .Validate(s => s.MaxRadiusKm is >= 1 and <= 50, "NearbyOfferAlerts:MaxRadiusKm must be between 1 and 50.")
    .Validate(s => s.MaxRecipients is >= 1 and <= 1000, "NearbyOfferAlerts:MaxRecipients must be between 1 and 1000.")
    .Validate(s => s.MaxParallelSends is >= 1 and <= 32, "NearbyOfferAlerts:MaxParallelSends must be between 1 and 32.")
    .Validate(s => s.MaxTitleLength is >= 10 and <= 120, "NearbyOfferAlerts:MaxTitleLength must be between 10 and 120.")
    .ValidateOnStart();
builder.Services.AddScoped<INotificationLocationRepository, MongoNotificationLocationRepository>();
builder.Services.AddOptions<NotificationLocationSettings>()
    .BindConfiguration("NotificationLocation")
    .Validate(settings => settings.LifetimeHours is > 0 and <= 24, "Location lifetime must be between 1 and 24 hours.")
    .ValidateOnStart();
builder.Services.AddOptions<Sensus.Application.Common.Settings.OfferSearchSettings>()
    .BindConfiguration(Sensus.Application.Common.Settings.OfferSearchSettings.SectionName)
    .Validate(s => s.DefaultRadiusKm is >= 1d and <= 50d, "OfferSearch:DefaultRadiusKm must be between 1 and 50.")
    .Validate(s => s.MaxRadiusKm is >= 1d and <= 50d, "OfferSearch:MaxRadiusKm must be between 1 and 50.")
    .Validate(s => s.GuestMaxRadiusKm is >= 1d and <= 2d, "OfferSearch:GuestMaxRadiusKm must be between 1 and 2.")
    .Validate(s => s.MaxCandidates is >= 10 and <= 500, "OfferSearch:MaxCandidates must be between 10 and 500.")
    .Validate(s => s.Weights.Text >= 0 && s.Weights.CategoryMatch >= 0 && s.Weights.Proximity >= 0 && s.Weights.Popularity >= 0 &&
                   (s.Weights.Text + s.Weights.CategoryMatch + s.Weights.Proximity + s.Weights.Popularity) > 0d,
        "OfferSearch:Weights must be non-negative and sum above 0.")
    .ValidateOnStart();
builder.Services.AddOptions<Sensus.Application.Common.Settings.OfferAlternativesSettings>()
    .BindConfiguration(Sensus.Application.Common.Settings.OfferAlternativesSettings.SectionName)
    .Validate(s => s.DefaultLimit is >= 1 and <= 10, "OfferAlternatives:DefaultLimit must be between 1 and 10.")
    .Validate(s => s.MaxLimit is >= 1 and <= 10, "OfferAlternatives:MaxLimit must be between 1 and 10.")
    .Validate(s => s.RegisteredMaxDistanceMeters is >= 100 and <= 50000, "OfferAlternatives:RegisteredMaxDistanceMeters must be between 100 and 50000.")
    .Validate(s => s.GuestMaxDistanceMeters is >= 100 and <= 2000, "OfferAlternatives:GuestMaxDistanceMeters must be between 100 and 2000.")
    .Validate(s => s.ComparablePriceRatio is > 0m and <= 5.0m, "OfferAlternatives:ComparablePriceRatio must be between 0 and 5.0.")
    .ValidateOnStart();
bool allowSimulatedPush = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
if (allowSimulatedPush && builder.Configuration.GetValue("Push:Simulate", true))
{
    builder.Services.AddSingleton<IPushDispatcher, SimulatedPushDispatcher>();
}
else
{
    builder.Services.AddSingleton<IAmazonSimpleSystemsManagement>(_ => new AmazonSimpleSystemsManagementClient());
    builder.Services.AddSingleton<FcmCredentials>();
    builder.Services.AddHttpClient<IPushDispatcher, FcmPushDispatcher>(client =>
    {
        client.BaseAddress = new Uri("https://fcm.googleapis.com/");
    }).RemoveAllLoggers();
}

// 3. Capa de Presentación / API
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<ICorrelationIdAccessor, CorrelationIdAccessor>();

// Configuración de Autenticación con JWT Bearer y validación de SecurityStamp
var jwtSettings = builder.Configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>() ?? new JwtSettings();
if (string.IsNullOrWhiteSpace(jwtSettings.Secret) && !string.IsNullOrWhiteSpace(configuredSecret))
{
    jwtSettings.Secret = configuredSecret;
}

var secretKey = !string.IsNullOrWhiteSpace(jwtSettings.Secret) ? Encoding.UTF8.GetBytes(jwtSettings.Secret) : RandomNumberGenerator.GetBytes(48);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(secretKey),
        ValidateIssuer = true,
        ValidIssuer = jwtSettings.Issuer,
        ValidateAudience = true,
        ValidAudience = jwtSettings.Audience,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };

    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = async context =>
        {
            var userPrincipal = context.Principal;
            if (userPrincipal is null)
            {
                context.Fail("Principal no disponible.");
                return;
            }

            var cancellationToken = context.HttpContext.RequestAborted;
            var cacheService = context.HttpContext.RequestServices.GetService<ICacheService>();
            var path = context.HttpContext.Request.Path.Value ?? string.Empty;
            var isLogoutPath = path.EndsWith("/auth/logout", StringComparison.OrdinalIgnoreCase);

            var jti = userPrincipal.FindFirstValue(JwtRegisteredClaimNames.Jti) ??
                      userPrincipal.FindFirstValue("jti");
            if (!isLogoutPath && cacheService is not null && !string.IsNullOrWhiteSpace(jti))
            {
                bool isRevoked = await cacheService.GetAsync<bool>(
                    JwtCacheKeys.RevokedToken(jti),
                    cancellationToken);
                if (isRevoked)
                {
                    context.Fail("El token JWT ha sido revocado.");
                    return;
                }
            }

            var isGuest = userPrincipal.IsInRole(RoleType.Invitado);
            if (isGuest)
            {
                // Las sesiones de invitado son efímeras y no requieren validación contra BD
                return;
            }

            var userIdString = userPrincipal.FindFirstValue(ClaimTypes.NameIdentifier) ??
                               userPrincipal.FindFirstValue("sub");

            if (!Guid.TryParse(userIdString, out var userId))
            {
                context.Fail("Identificador de usuario inválido en token.");
                return;
            }

            // Caché Redis/Valkey del SecurityStamp y estado de sesión con fallback transparente a MongoDB.
            var sessionSnapshot = cacheService is not null
                ? await cacheService.GetAsync<JwtUserValidationSnapshot>(
                    JwtCacheKeys.UserState(userId),
                    cancellationToken)
                : null;

            if (sessionSnapshot is null)
            {
                var userRepository = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
                var user = await userRepository.GetByIdAsync(userId, cancellationToken);
                if (user is null)
                {
                    context.Fail("El usuario no existe o se encuentra inactivo.");
                    return;
                }

                sessionSnapshot = JwtUserValidationSnapshot.FromUser(user);
                if (cacheService is not null && !sessionSnapshot.IsDeleted && sessionSnapshot.Estatus)
                {
                    await cacheService.SetForEntityAsync(
                        JwtCacheKeys.UserState(userId),
                        sessionSnapshot,
                        JwtCacheKeys.EntityName,
                        cancellationToken);
                }
            }

            // Spec 060 (FR-060-02, NFR-060-01): la baja lógica revoca los tokens ya emitidos sin esperar a su expiración.
            if (sessionSnapshot.IsDeleted || !sessionSnapshot.Estatus)
            {
                context.Fail("El usuario no existe o se encuentra inactivo.");
                return;
            }

            // Spec 020 (FR-020-04, NFR-020-01): una sanción vigente invalida de inmediato los tokens ya emitidos.
            var clock = context.HttpContext.RequestServices.GetRequiredService<IDateTimeProvider>();
            if (sessionSnapshot.IsSuspended(clock.UtcNow))
            {
                context.Fail("La cuenta se encuentra suspendida por una sanción.");
                return;
            }

            var tokenSecurityStamp = userPrincipal.FindFirstValue(JwtTokenGenerator.SecurityStampClaimType);

            // Spec 062 (FR-062-04): un token de desafío MFA solo es válido contra POST /api/v1/auth/mfa/verify.
            var tokenUse = userPrincipal.FindFirstValue(JwtTokenGenerator.TokenUseClaimType);
            if (string.Equals(tokenUse, JwtTokenGenerator.MfaChallengeTokenUse, StringComparison.OrdinalIgnoreCase))
            {
                var isMfaVerifyPath = path.EndsWith("/auth/mfa/verify", StringComparison.OrdinalIgnoreCase);
                if (!isMfaVerifyPath)
                {
                    context.Fail("Token de desafío MFA restringido exclusivamente a /auth/mfa/verify.");
                    return;
                }
            }

            // Spec 064 (FR-064-07): todo token de usuario registrado lleva SecurityStamp; si falta, se rechaza
            // en lugar de omitir la comparación (fail-closed).
            if (!isLogoutPath && string.IsNullOrWhiteSpace(tokenSecurityStamp))
            {
                context.Fail("El token no contiene el sello de seguridad de la sesión.");
                return;
            }

            if (!isLogoutPath && !string.Equals(tokenSecurityStamp, sessionSnapshot.SecurityStamp, StringComparison.Ordinal))
            {
                context.Fail("La sesión ha sido revocada o la contraseña fue restablecida.");
            }
        },
        OnChallenge = async context =>
        {
            context.HandleResponse();
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/problem+json";

            var correlationId = context.HttpContext.Items[CorrelationIdMiddleware.ItemKey]?.ToString()
                ?? context.HttpContext.Request.Headers[CorrelationIdMiddleware.HeaderKey].FirstOrDefault()
                ?? Guid.NewGuid().ToString("D");

            var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
            {
                Type = "https://datatracker.ietf.org/doc/html/rfc7235#section-3.1",
                Title = "Unauthorized",
                Status = StatusCodes.Status401Unauthorized,
                Detail = "No se proporcionó un token de autenticación válido o ha expirado.",
                Instance = context.HttpContext.Request.Path
            };
            problem.Extensions["correlationId"] = correlationId;

            await context.Response.WriteAsJsonAsync(problem);
        },
        OnForbidden = async context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/problem+json";

            var correlationId = context.HttpContext.Items[CorrelationIdMiddleware.ItemKey]?.ToString()
                ?? context.HttpContext.Request.Headers[CorrelationIdMiddleware.HeaderKey].FirstOrDefault()
                ?? Guid.NewGuid().ToString("D");

            var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
            {
                Type = "https://datatracker.ietf.org/doc/html/rfc7231#section-6.5.3",
                Title = "Forbidden",
                Status = StatusCodes.Status403Forbidden,
                Detail = "No tiene permisos suficientes para acceder a este recurso.",
                Instance = context.HttpContext.Request.Path
            };
            problem.Extensions["correlationId"] = correlationId;

            await context.Response.WriteAsJsonAsync(problem);
        }
    };
});

// Políticas de Autorización y Rate Limiting
builder.Services.AddAppAuthorizationPolicies();
builder.Services.AddSecurityRateLimiting(builder.Configuration);
builder.Services.AddHostedService<OfferExpirationBackgroundService>();
builder.Services.AddHostedService<OfferModerationRetryBackgroundService>();
builder.Services.AddHostedService<OfferClaimExpirationBackgroundService>();
builder.Services.AddHostedService<QuarantineRetentionBackgroundService>();
if (!isLambdaRuntime)
{
    // En Lambda la purga de recuperación la dispara EventBridge Scheduler (Spec 064, FR-064-05).
    builder.Services.AddHostedService<DeletedAccountPurgeBackgroundService>();
}

builder.Services.AddHostedService<InteractionStatsBackgroundService>();
builder.Services.AddHostedService<OfferCategoryMigrationHostedService>();

// Manejo global de excepciones con ProblemDetails (RFC 7807)
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

// Documentación OpenAPI unificada (Spec 011): única fuente en /openapi/v1.json servida también por Swagger UI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Sensus API",
        Version = "v1",
        Description = "API backend empresarial de Sensus con Clean Architecture, CQRS, MongoDB Atlas y autenticación JWT."
    });

    var securityScheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Description = "Pega aquí tu token JWT obtenido en /login",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    };

    options.AddSecurityDefinition("Bearer", securityScheme);

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecuritySchemeReference("Bearer", document),
            new List<string>()
        }
    });
});

// Health Checks
builder.Services.AddHealthChecks()
    .AddCheck<Sensus.Api.Health.MongoReadinessHealthCheck>("mongodb", tags: ["ready"])
    .AddCheck<Sensus.Api.Health.CacheHealthCheck>("cache", tags: ["ready"]);

// Configuración de CORS segura con allowlist explícita (nunca AllowAnyOrigin)
const string SensusCorsPolicy = "SensusCorsPolicy";
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy(SensusCorsPolicy, policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
        else if (builder.Environment.IsDevelopment())
        {
            policy.SetIsOriginAllowed(origin => Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback)
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
    });
});

var app = builder.Build();

// Pipeline HTTP
app.UseMiddleware<Sensus.Api.Middlewares.CorrelationIdMiddleware>();
// FR-015-01: las métricas envuelven todo el pipeline para medir la latencia completa y el estado final.
app.UseMiddleware<Sensus.Api.Middlewares.RequestMetricsMiddleware>();
app.UseExceptionHandler();
app.UseSecurityHeaders();
app.UseCors(SensusCorsPolicy);

// FR-011-05 (G-15): Swagger UI y el documento OpenAPI solo en Development.
if (HostingSecurityPolicy.ExposeApiDocs(app.Environment))
{
    app.UseSwagger(options => options.RouteTemplate = "openapi/{documentName}.json");
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/openapi/v1.json", "Sensus API v1");
        c.RoutePrefix = "swagger";
    });
}

if (HostingSecurityPolicy.SeedAdministrator(app.Environment, isLambdaRuntime))
{
    // Sembrado del usuario Administrador (si se configuran variables de entorno)
    using var scope = app.Services.CreateScope();
    var userRepository = scope.ServiceProvider.GetRequiredService<IUserRepository>();
    var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    await AdminUserSeeder.SeedAdminUserAsync(userRepository, passwordHasher, app.Configuration, logger);
}

// Antes, en Lambda se entraba a la rama de Swagger y producción nunca aplicaba HSTS.
if (HostingSecurityPolicy.UseHsts(app.Environment))
{
    app.UseHsts();
}

if (HostingSecurityPolicy.UseHttpsRedirection(app.Environment, isLambdaRuntime))
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
// El limitador va después de la autenticación para que las políticas "por usuario" (FR-038-06, FR-039-06)
// particionen por el sujeto del JWT; las solicitudes anónimas siguen particionando por IP.
// NFR-029-03: la clave de /recover debe calcularse antes del limitador.
app.UseRecoverEmailPartitionKey();
app.UseRateLimiter();
app.UseAuthorization();

// Endpoint de verificación de salud
// FR-016-01: liveness (sin dependencias externas) y /health como alias compatible.
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = _ => false });
// FR-016-02: readiness; responde 503 si MongoDB no está disponible.
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});

// Registro de endpoints
app.MapAuthEndpoints();
app.MapUserEndpoints();
app.MapMerchantEndpoints();
app.MapOfferEndpoints();
app.MapMediaEndpoints();
app.MapMediaDeliveryEndpoints();
app.MapModerationAuditEndpoints();
app.MapSanctionEndpoints();
app.MapAiEndpoints();
app.MapFriendEndpoints();
app.MapFeedEndpoints();
app.MapStoreReviewEndpoints();
app.MapCommunityEndpoints();
app.MapReportEndpoints();
app.MapInternalMaintenanceEndpoints();

await app.RunAsync();

// Requerido para WebApplicationFactory en pruebas
public partial class Program { }
