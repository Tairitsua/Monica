using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.EfCore.Stores;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Configuration.EfCore;

public sealed partial class DatabaseConfigurationStoreTests
{
    private static async Task<string> CreateMigratedDatabaseAsync()
    {
        var databasePath = CreateDatabasePath();
        await using var provider = CreateProvider(databasePath);
        await using var scope = provider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        await dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);
        return databasePath;
    }

    private static async Task<int> CountConfigurationTablesAsync(
        string databasePath,
        string? exactTableName = null)
    {
        await using var provider = CreateProvider(databasePath);
        await using var scope = provider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var connection = dbContext.Database.GetDbConnection();
        await dbContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = exactTableName is null
            ? "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name LIKE 'Configuration%'"
            : "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name = $tableName";
        if (exactTableName is not null)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "$tableName";
            parameter.Value = exactTableName;
            command.Parameters.Add(parameter);
        }

        var count = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return Convert.ToInt32(count);
    }
    private static ServiceProvider CreateProvider(
        string databasePath,
        IInterceptor? interceptor = null)
    {
        var inputPlan = MonicaConfigurationInputPlan.Create(inputs => inputs
            .UseDbConfigurationStore(options =>
            {
                ConfigurationStoreTestContextFactory.ConfigureOptions(
                    options,
                    $"Data Source={databasePath}");
                if (interceptor is not null)
                {
                    options.AddInterceptors(interceptor);
                }
            }));
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddConfiguration(inputPlan);
        });
        return builder.Services.BuildServiceProvider();
    }

    private static ConfigurationDefinition CreateDefinition(string definitionKey)
    {
        var definition = new ConfigurationDefinition
        {
            DefinitionKey = ConfigurationDefinitionKey.Normalize(definitionKey),
            SectionPath = definitionKey.Replace(".", ":", StringComparison.Ordinal),
            DisplayName = definitionKey,
            ClrTypeName = typeof(DatabaseConfigurationStoreTests).AssemblyQualifiedName!,
            FromProject = "Test.Project",
            Category = "Test",
            Root = new ConfigurationNodeDefinition
            {
                NodeKey = string.Empty,
                Name = "Options",
                RelativePath = LogicalPath.Root,
                ConfigurationPath = definitionKey.Replace(".", ":", StringComparison.Ordinal),
                ClrTypeName = typeof(object).AssemblyQualifiedName!,
                NodeKind = ConfigurationNodeKind.Object,
                IsNullable = false,
                Children =
                [
                    new ConfigurationNodeDefinition
                    {
                        NodeKey = "Enabled",
                        Name = "Enabled",
                        RelativePath = LogicalPath.FromProperties("Enabled"),
                        ConfigurationPath = definitionKey.Replace(".", ":", StringComparison.Ordinal) + ":Enabled",
                        ClrTypeName = typeof(bool).AssemblyQualifiedName!,
                        NodeKind = ConfigurationNodeKind.Scalar,
                        ValueKind = ConfigurationValueKind.Boolean,
                        IsNullable = false
                    }
                ]
            }
        };
        return definition;
    }

    private static string CreateDatabasePath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "monica-configuration-efcore-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "configuration.db");
    }
}
