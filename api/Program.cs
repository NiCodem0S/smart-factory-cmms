using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.Hubs;
using SmartFactoryCMMS.Api.ML;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Repositories;
using SmartFactoryCMMS.Api.Repositories.Abstract;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services;
using SmartFactoryCMMS.Api.Services.Abstract;
using SmartFactoryCMMS.Api.Simulation;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console()
    .WriteTo.File(
        path: "Logs/cmms-log-.txt",
        rollingInterval: RollingInterval.Day,
        fileSizeLimitBytes: 50_000_000,
        rollOnFileSizeLimit: true,
        retainedFileCountLimit: 14
    )
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog();

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 512 * 1024; // 512 KB default cap across all API endpoints
});

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(
        maxRetryCount: 4,
        maxRetryDelay: TimeSpan.FromSeconds(5),
        errorNumbersToAdd: [1205]));
});

builder.Services.AddMemoryCache();
builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
});
builder.Services.AddEndpointsApiExplorer();

// Swagger with JWT Bearer support
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "SmartFactoryCMMS API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme. Example: \"Bearer {token}\"",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

// JWT Authentication Setup with hard secret strength validation & compromised dev key guard
var jwtSecretKey = builder.Configuration["Jwt:SecretKey"];
JwtSecretValidator.Validate(jwtSecretKey, builder.Environment.IsDevelopment());

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
    options.SaveToken = false;
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            if (context.HttpContext.Request.Path.StartsWithSegments("/hubs/telemetry"))
            {
                var tickets = context.HttpContext.RequestServices.GetService<WsTicketService>();
                var isNegotiate = context.HttpContext.Request.Path.Value?
                    .EndsWith("/negotiate", StringComparison.OrdinalIgnoreCase) == true;

                // Resolve opaque wst_ ticket from Authorization header or query string (?ws_ticket= / ?access_token=)
                string? candidate = null;
                if (context.Request.Query.TryGetValue("ws_ticket", out var wsTicket))
                {
                    candidate = wsTicket.FirstOrDefault();
                }
                else if (context.Request.Query.TryGetValue("access_token", out var queryToken))
                {
                    candidate = queryToken.FirstOrDefault();
                }
                else if (context.Request.Headers.Authorization.FirstOrDefault() is { } authHeader &&
                         authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    candidate = authHeader["Bearer ".Length..].Trim();
                }

                if (WsTicketService.IsTicket(candidate) && tickets is not null)
                {
                    var resolved = tickets.ResolveTicket(candidate, consume: !isNegotiate);
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        context.Token = resolved;
                    }
                    else
                    {
                        // Prevent the opaque ticket string from being parsed as a JWT
                        context.Token = string.Empty;
                    }
                }
                else if (!string.IsNullOrEmpty(candidate) && context.Request.Query.ContainsKey("access_token"))
                {
                    context.Token = candidate;
                }
            }
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            var stampService = context.HttpContext.RequestServices.GetService<ISecurityStampService>();
            if (stampService is null) return;

            var userIdRaw = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!Guid.TryParse(userIdRaw, out var userId))
            {
                context.Fail("Invalid user identifier claim.");
                return;
            }

            var jti = context.Principal?.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
            DateTimeOffset? issuedAtUtc = null;
            var iatRaw = context.Principal?.FindFirst(JwtRegisteredClaimNames.Iat)?.Value;
            if (long.TryParse(iatRaw, out var iatUnix))
            {
                issuedAtUtc = DateTimeOffset.FromUnixTimeSeconds(iatUnix);
            }

            if (await stampService.IsTokenRevokedAsync(userId, issuedAtUtc, jti, context.HttpContext.RequestAborted))
            {
                context.Fail("Session has been revoked.");
            }
        }
    };
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecretKey!.Trim())),
        ValidateIssuer = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidateAudience = true,
        ValidAudience = builder.Configuration["Jwt:Audience"],
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };
});

builder.Services.AddAuthorization();

// Rate Limiting across all endpoints (global default + strict per-feature policies)
static string PartitionByUserOrIp(HttpContext ctx)
{
    var userId = ctx.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    if (!string.IsNullOrEmpty(userId))
    {
        return $"user:{userId}";
    }

    return $"ip:{ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
}

static string PartitionByIp(HttpContext ctx) =>
    $"ip:{ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, ct) =>
    {
        var retryAfterSeconds = 60;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        context.HttpContext.Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            message = $"Too many requests. Please wait {retryAfterSeconds} seconds and try again.",
            retryAfterSeconds
        }, ct);
    };

    // Global baseline limiter covering every HTTP endpoint
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        if (ctx.Request.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            return RateLimitPartition.GetNoLimiter("cors-preflight");
        }

        return RateLimitPartition.GetSlidingWindowLimiter(
            PartitionByUserOrIp(ctx),
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 240,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 4,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
    });

    options.AddPolicy("auth-login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        PartitionByIp(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("auth-refresh", ctx => RateLimitPartition.GetFixedWindowLimiter(
        PartitionByIp(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("telemetry-ingest", ctx => RateLimitPartition.GetSlidingWindowLimiter(
        PartitionByIp(ctx),
        _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 300,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = 0
        }));

    options.AddPolicy("heavy-reports", ctx => RateLimitPartition.GetSlidingWindowLimiter(
        PartitionByUserOrIp(ctx),
        _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 3,
            QueueLimit = 0
        }));

    options.AddPolicy("sensitive-write", ctx => RateLimitPartition.GetFixedWindowLimiter(
        PartitionByUserOrIp(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 2;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

var configuredCorsOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>()?
    .Where(o => !string.IsNullOrWhiteSpace(o))
    .Select(o => o.Trim().TrimEnd('/'))
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();

var allowedCorsOrigins = configuredCorsOrigins is { Length: > 0 }
    ? configuredCorsOrigins
    : new[] { "http://localhost:5173", "https://localhost:5173" };

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowReactApp", policy =>
    {
        policy.WithOrigins(allowedCorsOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

builder.Services.AddHttpContextAccessor();

// Security Services
builder.Services.AddOptions<SmartFactoryCMMS.Api.Configuration.DemoModeOptions>()
    .Bind(builder.Configuration.GetSection(SmartFactoryCMMS.Api.Configuration.DemoModeOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<IDemoModeService, DemoModeService>();
builder.Services.AddSingleton<LoginLockoutService>();
builder.Services.AddSingleton<ISecurityStampService, SecurityStampService>();
builder.Services.AddSingleton<HubConnectionTracker>();
builder.Services.AddSingleton<WsTicketService>();
builder.Services.AddSingleton<SecurityAuditLogger>();

// Dependency Injection
builder.Services.AddScoped<IMachineRepository, MachineRepository>();
builder.Services.AddScoped<IFactoryHallRepository, FactoryHallRepository>();
builder.Services.AddScoped<IProductionLinesRepository, ProductionLinesRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<IRefreshTokenService, RefreshTokenService>();
builder.Services.AddScoped<IUserContext, UserContext>();
builder.Services.AddSingleton<IFailurePredictionEngine, OnnxFailurePredictionService>();
builder.Services.AddScoped<PredictiveHealthService>();
builder.Services.AddSingleton<RedisConnectionProvider>();
builder.Services.AddHealthChecks().AddCheck<RedisHealthCheck>("simulation-redis");
builder.Services.AddSingleton<ISimulationStateStore, RedisSimulationStateStore>();
builder.Services.AddSingleton<SimulationDiagnostics>();
builder.Services.AddSingleton<TelemetryChannel>();
builder.Services.AddSingleton<ITelemetryHistoryQueue, RedisTelemetryStreamQueue>();
builder.Services.AddSingleton<TelemetryIngestionService>();
builder.Services.AddScoped<ISimulationCheckpointStore, SimulationCheckpointStore>();
builder.Services.AddSignalR(hubOptions =>
{
    hubOptions.MaximumReceiveMessageSize = 16 * 1024; // 16 KB cap per SignalR frame
    hubOptions.MaximumParallelInvocationsPerClient = 2;
}).AddJsonProtocol(o =>
    o.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddSingleton<SimulationOrchestrator>();
builder.Services.AddHostedService<TelemetryPersister>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SimulationOrchestrator>());
builder.Services.AddHostedService<SimulationAutomationService>();
builder.Services.AddHostedService<SimulationCheckpointService>();
builder.Services.AddHostedService<TelemetryRetentionService>();
builder.Services.AddHostedService<DeviceWatchdogService>();
builder.Services.AddSingleton<DemoMaintenanceService>();
builder.Services.AddHostedService<DemoMaintenanceHostedService>();
builder.Services.AddHostedService<PredictiveHealthHostedService>();
builder.Services.AddOptions<SmartFactoryCMMS.Api.Configuration.SimulationOptions>()
    .Bind(builder.Configuration.GetSection(SmartFactoryCMMS.Api.Configuration.SimulationOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Paging options from configuration
builder.Services.Configure<SmartFactoryCMMS.Api.Configuration.PagingOptions>(builder.Configuration.GetSection("Paging"));
builder.Services.AddScoped<SmartFactoryCMMS.Api.Filters.PagingValidationAttribute>();

builder.Services.AddExceptionHandler<SmartFactoryCMMS.Api.Middleware.GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

var app = builder.Build();

app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Security response headers across all API responses
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
        if (!context.Request.Path.StartsWithSegments("/swagger"))
        {
            headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
        }
        return Task.CompletedTask;
    });
    await next();
});

if (!string.Equals(builder.Configuration["DisableHttpsRedirection"], "true", StringComparison.OrdinalIgnoreCase))
{
    app.UseHttpsRedirection();
}

app.UseExceptionHandler();

app.UseCors("AllowReactApp");

app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapControllers();
app.MapHub<TelemetryHub>("/hubs/telemetry", options => options.CloseOnAuthenticationExpiration = true);
app.MapHealthChecks("/health/simulation-redis")
    .RequireAuthorization(new AuthorizeAttribute { Roles = "SuperAdmin,HallAdmin" });

using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var context = services.GetRequiredService<ApplicationDbContext>();
        if (context.Database.IsRelational())
        {
            context.Database.Migrate();
        }
        DatabaseSeeder.Seed(context);
        var demoOpts = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmartFactoryCMMS.Api.Configuration.DemoModeOptions>>().Value;
        DatabaseSeeder.SeedOwnerAccount(context, demoOpts);
        SimulationProfileSeeder.Seed(context);
        SimulationProfileSeeder.ApplyBaselineDefaults(context);
        DatabaseSeeder.EnsureSevenDayTelemetryHistory(context);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error occurred during seeding data: {ex}");
    }
}

app.Run();
