using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Configuration;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure;
using ChurnIntelligence.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddInfrastructure(builder.Configuration);

var authSecurityOptions = builder.Configuration
    .GetSection(AuthSecurityOptions.SectionName)
    .Get<AuthSecurityOptions>() ?? new AuthSecurityOptions();

var openApiOptions = builder.Configuration
    .GetSection(OpenApiOptions.SectionName)
    .Get<OpenApiOptions>() ?? new OpenApiOptions();

var reverseProxyOptions = builder.Configuration
    .GetSection(ReverseProxyOptions.SectionName)
    .Get<ReverseProxyOptions>() ?? new ReverseProxyOptions();

if (reverseProxyOptions.Enabled)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = Math.Max(1, reverseProxyOptions.ForwardLimit);

        if (reverseProxyOptions.KnownProxies.Length > 0 || reverseProxyOptions.KnownNetworks.Length > 0)
        {
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            foreach (var rawProxy in reverseProxyOptions.KnownProxies)
            {
                if (!IPAddress.TryParse(rawProxy?.Trim(), out var proxyIp))
                {
                    throw new InvalidOperationException(
                        $"ReverseProxy:KnownProxies contains an invalid IP address: '{rawProxy}'.");
                }

                options.KnownProxies.Add(proxyIp);
            }

            foreach (var rawNetwork in reverseProxyOptions.KnownNetworks)
            {
                if (string.IsNullOrWhiteSpace(rawNetwork) ||
                    !System.Net.IPNetwork.TryParse(rawNetwork.Trim(), out var network))
                {
                    throw new InvalidOperationException(
                        $"ReverseProxy:KnownNetworks contains an invalid CIDR network: '{rawNetwork}'.");
                }

                options.KnownIPNetworks.Add(network);
            }
        }
    });
}

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "application/problem+json; charset=utf-8";

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests.",
            Detail = "Too many authentication requests. Please retry later."
        };

        await context.HttpContext.Response.WriteAsync(
            JsonSerializer.Serialize(problem),
            cancellationToken);
    };

    options.AddPolicy("auth", httpContext =>
    {
        if (!authSecurityOptions.EnableRateLimiting)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var partitionKey = ClientIpRateLimitResolver.ResolvePartitionKey(httpContext, reverseProxyOptions);
        var permitLimit = Math.Max(1, authSecurityOptions.PermitLimit);
        var windowSeconds = Math.Max(1, authSecurityOptions.WindowSeconds);

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromSeconds(windowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("auth-refresh", httpContext =>
    {
        if (!authSecurityOptions.EnableRateLimiting)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var partitionKey = $"refresh:{ClientIpRateLimitResolver.ResolvePartitionKey(httpContext, reverseProxyOptions)}";
        var permitLimit = Math.Max(1, authSecurityOptions.RefreshPermitLimit);
        var windowSeconds = Math.Max(1, authSecurityOptions.RefreshWindowSeconds);

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromSeconds(windowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddScoped<IAuthorizationHandler, TenantRoleAuthorizationHandler>();

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(TenantPolicies.TenantRead, policy => policy
        .RequireAuthenticatedUser()
        .AddRequirements(new TenantRoleRequirement(
            TenantRoles.Owner,
            TenantRoles.Admin,
            TenantRoles.Analyst,
            TenantRoles.Viewer)))
    .AddPolicy(TenantPolicies.TenantWrite, policy => policy
        .RequireAuthenticatedUser()
        .AddRequirements(new TenantRoleRequirement(
            TenantRoles.Owner,
            TenantRoles.Admin,
            TenantRoles.Analyst)))
    .AddPolicy(TenantPolicies.TenantManageMembers, policy => policy
        .RequireAuthenticatedUser()
        .AddRequirements(new TenantRoleRequirement(
            TenantRoles.Owner,
            TenantRoles.Admin)))
    .AddPolicy(TenantPolicies.TenantOwner, policy => policy
        .RequireAuthenticatedUser()
        .AddRequirements(new TenantRoleRequirement(
            TenantRoles.Owner)))
    .SetFallbackPolicy(new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build());

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (reverseProxyOptions.Enabled)
{
    app.UseForwardedHeaders();
}

if (openApiOptions.IsEnabled(app.Environment.IsDevelopment()))
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseHttpsRedirection();

app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = WriteSafeHealthResponseAsync
}).AllowAnonymous();

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResultStatusCodes =
    {
        [HealthStatus.Healthy] = StatusCodes.Status200OK,
        [HealthStatus.Degraded] = StatusCodes.Status200OK,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
    },
    ResponseWriter = WriteSafeHealthResponseAsync
}).AllowAnonymous();

app.MapControllers();

app.Run();

static Task WriteSafeHealthResponseAsync(HttpContext context, HealthReport report)
{
    context.Response.ContentType = "application/json; charset=utf-8";

    var payload = new
    {
        status = report.Status.ToString(),
        checks = report.Entries.Select(entry => new
        {
            name = entry.Key,
            status = entry.Value.Status.ToString()
        })
    };

    return context.Response.WriteAsync(JsonSerializer.Serialize(payload));
}

public partial class Program;
