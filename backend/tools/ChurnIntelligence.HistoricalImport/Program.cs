using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.HistoricalImport;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChurnIntelligence.HistoricalImport;

internal sealed class HistoricalImportEntryPoint
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var options = CliArguments.Parse(args);
            if (options.ShowHelp)
            {
                Console.WriteLine(CliArguments.GetUsage());
                return 0;
            }

            var configuration = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                .AddUserSecrets<HistoricalImportEntryPoint>(optional: true)
                .AddEnvironmentVariables()
                .Build();

            var connectionString = configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                Console.Error.WriteLine(
                    "Error: Database connection is not configured. Set 'ConnectionStrings:DefaultConnection' via User Secrets or the 'ConnectionStrings__DefaultConnection' environment variable.");
                return 1;
            }

            var services = new ServiceCollection();
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<TenantContext>();
            services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
            services.AddScoped<ITenantContextSetter>(sp => sp.GetRequiredService<TenantContext>());
            services.AddScoped<IHistoricalImportService, HistoricalImportService>();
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

            var importService = scope.ServiceProvider.GetRequiredService<IHistoricalImportService>();
            if (options.ModelOnly)
            {
                var modelReport = await importService.RegisterModelOnlyAsync(new ModelOnlyImportRequest(
                    options.ModelMetadataPath,
                    options.ArtifactPathOverride,
                    options.Apply));

                PrintModelOnlyReport(modelReport);
                return 0;
            }

            var report = await importService.ExecuteAsync(new HistoricalImportRequest(
                options.TenantId,
                options.SourceDirectory,
                options.ModelMetadataPath,
                options.ArtifactPathOverride,
                options.Apply));

            PrintReport(report);
            return 0;
        }
        catch (HistoricalImportValidationException ex)
        {
            Console.Error.WriteLine($"Validation error: {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Import failed ({ex.GetType().Name}). Check database connectivity and schema state.");
            return 2;
        }
    }

    private static void PrintModelOnlyReport(ModelOnlyImportReport report)
    {
        Console.WriteLine("============================================================");
        Console.WriteLine($"Mode                     : {(report.Applied ? "APPLY MODEL-ONLY (changes committed)" : "DRY-RUN MODEL-ONLY (no database writes)")}");
        Console.WriteLine("Tenant / CSV Import      : skipped (--model-only)");
        Console.WriteLine("------------------------------------------------------------");
        Console.WriteLine($"ModelVersion             : {report.ModelVersion.Version} ({report.ModelVersion.ModelName} / {report.ModelVersion.ConfigurationKey})");
        Console.WriteLine($"ModelVersion Status      : {report.ModelVersion.Status}");
        if (report.ModelVersion.Status is ModelVersionImportStatus.WillCreate or ModelVersionImportStatus.Created)
        {
            Console.WriteLine("ModelVersion Activation  : inactive (candidate version; never promoted automatically)");
        }
        Console.WriteLine($"Artifact Location        : {report.ModelVersion.ArtifactLocation}");
        Console.WriteLine($"Artifact SHA-256         : {report.ModelVersion.ArtifactSha256}");
        Console.WriteLine("============================================================");
    }

    private static void PrintReport(HistoricalImportReport report)
    {
        Console.WriteLine("============================================================");
        Console.WriteLine($"Mode                     : {(report.Applied ? "APPLY (changes committed)" : "DRY-RUN (no database writes)")}");
        Console.WriteLine($"Target TenantId          : {report.TenantId}");
        Console.WriteLine("------------------------------------------------------------");
        Console.WriteLine($"Plans (reference only)   : {report.TotalPlanRows}");
        Console.WriteLine($"Accounts (source rows)   : {report.TotalAccountRows}");
        Console.WriteLine($"Accounts (importable)    : {report.ImportableAccounts}");
        Console.WriteLine($"Accounts (existing)      : {report.ExistingAccounts}");
        Console.WriteLine($"Accounts (to create)     : {report.AccountsToCreate}");
        Console.WriteLine($"Accounts (created)       : {report.AccountsCreated}");
        Console.WriteLine("------------------------------------------------------------");
        Console.WriteLine($"Subscriptions (source)   : {report.TotalSubscriptionRows}");
        Console.WriteLine($"Subscriptions (valid)    : {report.ImportableSubscriptions}");
        Console.WriteLine($"Subscriptions (existing) : {report.ExistingSubscriptions}");
        Console.WriteLine($"Subscriptions (to create): {report.SubscriptionsToCreate}");
        Console.WriteLine($"Subscriptions (created)  : {report.SubscriptionsCreated}");
        Console.WriteLine("------------------------------------------------------------");
        Console.WriteLine($"ModelVersion             : {report.ModelVersion.Version} ({report.ModelVersion.ModelName} / {report.ModelVersion.ConfigurationKey})");
        Console.WriteLine($"ModelVersion Status      : {report.ModelVersion.Status}");
        if (report.ModelVersion.Status is ModelVersionImportStatus.WillCreate or ModelVersionImportStatus.Created)
        {
            Console.WriteLine("ModelVersion Activation  : inactive (candidate version; promote explicitly via ChurnIntelligence.ModelGovernance)");
        }
        Console.WriteLine($"Artifact Location        : {report.ModelVersion.ArtifactLocation}");
        Console.WriteLine($"Artifact SHA-256         : {report.ModelVersion.ArtifactSha256}");

        if (report.SkippedRecords.Count > 0)
        {
            Console.WriteLine("------------------------------------------------------------");
            Console.WriteLine($"Skipped Records ({report.SkippedRecords.Count}):");
            foreach (var skipped in report.SkippedRecords)
            {
                Console.WriteLine($"  - [{skipped.EntityType}] {skipped.ExternalId}: {skipped.Reason}");
            }
        }

        Console.WriteLine("============================================================");
    }
}
