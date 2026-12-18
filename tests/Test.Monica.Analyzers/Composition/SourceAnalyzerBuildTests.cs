using System.Diagnostics;
using System.Reflection;
using System.Security;
using Xunit;

namespace Test.Monica.Analyzers.Composition;

public sealed class SourceAnalyzerBuildTests
{
    [Fact]
    public async Task Build_WhenReferencingCoreSource_ShouldEnforceOnlyCompositionRules()
    {
        var directory = Directory.CreateTempSubdirectory("monica-composition-");
        try
        {
            var root = SecurityElement.Escape(FindRepositoryRoot());
            File.WriteAllText(Path.Combine(directory.FullName, "Consumer.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="{{root}}/src/Foundation/Monica.Core/Monica.Core.csproj" />
                    <ProjectReference Include="{{root}}/src/Application/Monica.Application/Monica.Application.csproj" />
                  </ItemGroup>
                  <Import Project="{{root}}/Directory.Build.targets" />
                </Project>
                """);
            // Direct activation would trigger MO1003 if the application analyzer leaked into this consumer.
            File.WriteAllText(Path.Combine(directory.FullName, "Consumer.cs"), """
                using Monica.Application.Abstractions;
                using Monica.Core.Modularity.Abstractions;

                public sealed class QueryHandlerRead : QueryHandler { }
                public sealed class Options : ModuleOptions<Sample> { }
                public partial class Sample : MonicaModule<Options>
                {
                    public QueryHandlerRead Create() => new QueryHandlerRead();
                }
                """);
            var module = Path.Combine(directory.FullName, "Module.cs");
            File.WriteAllText(module, """
                using System.Threading.Tasks;
                using Monica.Core.Modularity.Abstractions;
                public partial class Sample
                {
                    public Sample() => _ = Option;
                    public override async void ConfigureServices(ModuleContext<Options> context) => await Task.Yield();
                }
                """);
            var invalid = await BuildAsync(directory, restore: true);
            Assert.NotEqual(0, invalid.ExitCode);
            Assert.Contains("error MO2001", invalid.Output);
            Assert.Contains("error MO2002", invalid.Output);
            Assert.DoesNotContain("MO1003", invalid.Output);

            File.WriteAllText(module, """
                using Monica.Core.Modularity.Abstractions;
                public partial class Sample
                {
                    public override void ConfigureServices(ModuleContext<Options> context) => _ = Option;
                }
                """);
            var valid = await BuildAsync(directory, restore: false);
            Assert.True(valid.ExitCode == 0, $"Consumer build exited with {valid.ExitCode}.{Environment.NewLine}{valid.Output}");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Output)> BuildAsync(DirectoryInfo directory, bool restore)
    {
        var configuration = typeof(SourceAnalyzerBuildTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!;
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory.FullName,
            // A child process can keep stdout open after dotnet exits. Read diagnostics from MSBuild's own log.
            ArgumentList =
            {
                "build", "--no-dependencies", "--disable-build-servers", "-m:1", "-c", configuration.Configuration,
                "--nologo", "-noConsoleLogger", "-fileLogger", "-fileLoggerParameters:LogFile=build.log;Verbosity=minimal"
            },
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (!restore) start.ArgumentList.Add("--no-restore");
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw;
        }
        return (process.ExitCode, File.ReadAllText(Path.Combine(directory.FullName, "build.log")));
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Monica.slnx")))
                return directory.FullName;

        throw new DirectoryNotFoundException("Run the source analyzer build test from the Monica checkout.");
    }
}
