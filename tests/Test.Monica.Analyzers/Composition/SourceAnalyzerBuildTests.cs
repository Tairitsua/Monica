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
                    <ProjectReference Include="{{root}}/src/Application/Monica.ApplicationModel/Monica.ApplicationModel.csproj" />
                  </ItemGroup>
                  <Import Project="{{root}}/Directory.Build.targets" />
                </Project>
                """);
            // Direct activation would trigger MO1003 if the application analyzer leaked into this consumer.
            File.WriteAllText(Path.Combine(directory.FullName, "Consumer.cs"), """
                using Monica.ApplicationModel.Annotations;
                using Monica.Core.Modularity.Abstractions;

                [OperationGroup]
                public sealed class Operation { }
                public sealed class Options : ModuleOptions<Sample> { }
                public partial class Sample : MonicaModule<Options>
                {
                    public Operation Create() => new Operation();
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
            var invalid = await BuildAsync(directory);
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
            var valid = await BuildAsync(directory);
            Assert.True(valid.ExitCode == 0, valid.Output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Output)> BuildAsync(DirectoryInfo directory)
    {
        var configuration = typeof(SourceAnalyzerBuildTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!;
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory.FullName,
            // Reused MSBuild nodes can keep the redirected output pipes open after the build exits.
            ArgumentList = { "build", "--no-dependencies", "--disable-build-servers", "-c", configuration.Configuration, "--nologo" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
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
        return (process.ExitCode, await output + await error);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Monica.slnx")))
                return directory.FullName;

        throw new DirectoryNotFoundException("Run the source analyzer build test from the Monica checkout.");
    }
}
