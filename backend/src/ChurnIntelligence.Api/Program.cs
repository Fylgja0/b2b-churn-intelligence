using System.Text.Json;
using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddInfrastructure(builder.Configuration);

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
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseHttpsRedirection();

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
