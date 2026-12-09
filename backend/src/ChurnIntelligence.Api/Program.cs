using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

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

app.MapControllers();

app.Run();

public partial class Program;
