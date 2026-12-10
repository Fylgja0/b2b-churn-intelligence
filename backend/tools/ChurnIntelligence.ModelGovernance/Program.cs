using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.ModelVersions;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChurnIntelligence.ModelGovernance;

internal sealed class ModelGovernanceEntryPoint
{
    public static async Task<int> Main(string[] args)
    {
        return await ExecuteAsync(
            args,
            promoteFunc: null,
            Console.Out,
            Console.Error);
    }

    internal static async Task<int> ExecuteAsync(
        string[] args,
        Func<string, CancellationToken, Task<ModelVersionPromotionResult>>? promoteFunc,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var options = CliArguments.Parse(args);
            if (options.ShowHelp)
            {
                await stdout.WriteLineAsync(CliArguments.GetUsage());
                return 0;
            }

            if (!options.Confirm)
            {
                await stderr.WriteLineAsync(
                    $"Promotion aborted: '--confirm' is required to activate model version '{options.Version}'. No database changes were made.");
                return 1;
            }

            ModelVersionPromotionResult result;
            if (promoteFunc is not null)
            {
                result = await promoteFunc(options.Version, cancellationToken);
            }
            else
            {
                var configuration = new ConfigurationBuilder()
                    .SetBasePath(Directory.GetCurrentDirectory())
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                    .AddUserSecrets<ModelGovernanceEntryPoint>(optional: true)
                    .AddEnvironmentVariables()
                    .Build();

                var connectionString = configuration.GetConnectionString("DefaultConnection");
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    await stderr.WriteLineAsync(
                        "Error: Database connection is not configured. Set 'ConnectionStrings:DefaultConnection' via User Secrets or the 'ConnectionStrings__DefaultConnection' environment variable.");
                    return 1;
                }

                var services = new ServiceCollection();
                services.AddScoped<TenantContext>();
                services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
                services.AddScoped<ITenantContextSetter>(sp => sp.GetRequiredService<TenantContext>());
                services.AddScoped<IModelVersionPromotionService, ModelVersionPromotionService>();
                services.AddDbContext<AppDbContext>(dbOptions =>
                    dbOptions
                        .UseNpgsql(
                            connectionString,
                            npgsql => npgsql
                                .MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)
                                .MigrationsHistoryTable("ef_migrations_history"))
                        .UseSnakeCaseNamingConvention());

                await using var serviceProvider = services.BuildServiceProvider();
                using var scope = serviceProvider.CreateScope();

                var promotionService = scope.ServiceProvider.GetRequiredService<IModelVersionPromotionService>();
                result = await promotionService.PromoteByVersionAsync(options.Version, cancellationToken);
            }

            return await WriteResultAsync(result, stdout, stderr);
        }
        catch (ModelGovernanceCliException ex)
        {
            await stderr.WriteLineAsync($"Argument error: {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync(
                $"Promotion failed ({ex.GetType().Name}). Check database connectivity and schema state.");
            return 2;
        }
    }

    private static async Task<int> WriteResultAsync(
        ModelVersionPromotionResult result,
        TextWriter stdout,
        TextWriter stderr)
    {
        switch (result.Status)
        {
            case ModelVersionPromotionStatus.Promoted:
                await stdout.WriteLineAsync("============================================================");
                await stdout.WriteLineAsync("Model Promotion          : SUCCEEDED");
                await stdout.WriteLineAsync($"Previous Active Version  : {result.PreviousActiveVersion ?? "(none)"}");
                await stdout.WriteLineAsync($"New Active Version       : {result.TargetVersion}");
                await stdout.WriteLineAsync($"Validation Status        : {result.TargetValidationStatus}");
                await stdout.WriteLineAsync("============================================================");
                return 0;

            case ModelVersionPromotionStatus.AlreadyActive:
                await stdout.WriteLineAsync("============================================================");
                await stdout.WriteLineAsync("Model Promotion          : ALREADY ACTIVE (no changes made)");
                await stdout.WriteLineAsync($"Active Version           : {result.TargetVersion}");
                await stdout.WriteLineAsync($"Validation Status        : {result.TargetValidationStatus}");
                await stdout.WriteLineAsync("============================================================");
                return 0;

            case ModelVersionPromotionStatus.NotFound:
                await stderr.WriteLineAsync($"Promotion failed: {result.Message ?? $"Model version '{result.TargetVersion}' was not found."}");
                return 1;

            case ModelVersionPromotionStatus.NotEligible:
                await stderr.WriteLineAsync($"Promotion rejected: {result.Message ?? $"Model version '{result.TargetVersion}' is not eligible for promotion."}");
                return 1;

            default:
                await stderr.WriteLineAsync("Promotion failed with an unexpected status.");
                return 2;
        }
    }
}
