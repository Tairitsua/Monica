using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Monica.Core.Analyzers;
using Xunit;

namespace Test.Monica.Analyzers.Composition;

public sealed class CompositionAnalyzerTests
{
    private const string MODULE = """
        #nullable enable
        using System;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.Hosting;
        using Monica.Core.Modularity.Abstractions;
        using Monica.Core.Modularity.Extensions;

        public sealed class Options : ModuleOptions<Sample> { }
        public partial class Sample : MonicaModule<Options> { }

        """;

    private static readonly MetadataReference[] _references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)).ToArray();

    [Theory]
    [InlineData("public Sample()")]
    [InlineData("public override void Describe(ModuleDescriptor module)")]
    public Task Analyze_WhenModuleIsUnbound_ShouldRejectDirectStateAccess(string declaration) =>
        VerifyAsync(MODULE + $$"""
            public partial class Sample
            {
                {{declaration}}
                {
                    _ = Option; // MO2001
                    _ = this.Application; // MO2001
                    _ = base.Logger; // MO2001
                    _ = ModuleKey; // MO2001
                    _ = this.GetOptions<Sample, Options>(); // MO2001
                    base.TryGetOptions<Sample, Options>(out _); // MO2001
                    _ = IsModuleRegistered<Sample>(); // MO2001
                    ScheduleStartupWork("load", () => { }); // MO2001
                    base.ScheduleStartupWork("load", () => { }, () => { }); // MO2001
                    this.UseCompositionLoggerFactory(null!); // MO2001
                }
            }
            """);

    [Fact]
    public Task Analyze_WhenAccessIsDeferredOrOnAnotherInstance_ShouldIgnoreIt() =>
        VerifyAsync(MODULE + """
            public partial class Sample
            {
                public Sample() { Action deferred = () => _ = Option; }
                public override void Describe(ModuleDescriptor module)
                {
                    _ = nameof(Option);
                    _ = nameof(Application);
                    _ = nameof(this.Logger);
                    var other = new Sample();
                    _ = other.Option;
                    _ = other.ModuleKey;
                    _ = other.IsModuleRegistered<Sample>();
                    _ = new { Option = 1, Logger = 2 }.Option;
                    Action deferred = delegate { _ = Application; };
                    void Local() => _ = base.Logger;
                    Local();
                    Helper();
                    module.Require<ConsoleModule, ConsoleOptions>(opt => opt.ConfigureNavigation(reg => _ = Option));
                }
                private void Helper() => _ = ModuleKey;
                public void Describe(int other) => _ = Option;
                public override void ConfigureServices(ModuleContext<Options> context) => _ = Option;
                public override void ConfigureBuilder(ModuleBuilderContext<Options> context) => _ = Application;
                public override void ValidateOptions(Options options, string? profileName) => _ = Logger;
            }
            public sealed class ConsoleModule : MonicaModule<ConsoleOptions> { }
            public sealed class ConsoleOptions : ModuleOptions<ConsoleModule>
            {
                public void ConfigureNavigation(Action<object> callback) { }
            }
            """);

    [Fact]
    public Task Analyze_WhenMembersAreHiddenOrOverriddenThroughABaseClass_ShouldUseTheOriginalDeclaration() =>
        VerifyAsync(MODULE + """
            public partial class Sample
            {
                protected new int Option => 1;
                protected new bool IsModuleRegistered<T>() => true;
                public override void Describe(ModuleDescriptor module) { }
            }
            public class Derived : Sample
            {
                public override void Describe(ModuleDescriptor module)
                {
                    _ = Option;
                    _ = IsModuleRegistered<Sample>();
                    _ = this.Application; // MO2001
                }
            }
            public class Unrelated
            {
                public int Option => 1;
                public Unrelated() => _ = Option;
            }
            """);

    [Fact]
    public Task Analyze_WhenLifecycleIsAsyncVoid_ShouldRejectOnlyOverridesAndInterfaceImplementations() =>
        VerifyAsync(MODULE + """
            public partial class Sample
            {
                public override async void Describe(ModuleDescriptor module) => await Task.Yield(); // MO2002
                public override async void ValidateOptions(Options options, string? profileName) => await Task.Yield(); // MO2002
                public override async void DeclareContracts(ModuleContractDescriptor<Options> c) => await Task.Yield(); // MO2002
                public override async void ConfigureBuilder(ModuleBuilderContext<Options> c) => await Task.Yield(); // MO2002
                public override async void ConfigureServices(ModuleContext<Options> c) => await Task.Yield(); // MO2002
                public override async void DeclareTypeDiscovery(TypeDiscoveryPlan<Options> d) => await Task.Yield(); // MO2002
                public override async void PostConfigureServices(ModuleContext<Options> c) => await Task.Yield(); // MO2002
                public override async void ConfigureApplicationBuilder(WebModuleContext<Options> c) => await Task.Yield(); // MO2002
                public override async void ConfigureEndpoints(WebModuleContext<Options> c) => await Task.Yield(); // MO2002
                public async void Describe(int unrelated) => await Task.Yield();
                public async void PrepareApplication(IMonicaBuilder b, IHostApplicationBuilder h) => await Task.Yield();
            }
            public sealed class Derived : Sample
            {
                public override async void Describe(ModuleDescriptor module) => await Task.Yield(); // MO2002
            }
            public class Authority : IApplicationCompositionModule
            {
                public async void PrepareApplication(IMonicaBuilder b, IHostApplicationBuilder h) => await Task.Yield(); // MO2002
                async void IApplicationCompositionModule.RegisterApplication(IMonicaBuilder b, IHostApplicationBuilder h) => await Task.Yield(); // MO2002
                public async void RegisterApplication(int other) => await Task.Yield();
            }
            """);

    [Fact]
    public Task Analyze_WhenCompositionTakesActions_ShouldRejectAsyncDelegatesAtEachCallSite() =>
        VerifyAsync(MODULE + """
            public partial class Sample
            {
                private static async void Configure(Options options) => await Task.Yield();
                private static async void Compose(IMonicaBuilder builder) => await Task.Yield();
                public void Register(IHostApplicationBuilder host, IMonicaBuilder b, ModuleRegistration<Sample, Options> r,
                    ModuleDescriptor module, TypeDiscoveryPlan<Options> discovery, WebModuleContext<Options> context)
                {
                    host.AddMonica(async m => await Task.Yield()); // MO2002
                    host.AddMonica(async delegate { await Task.Yield(); }); // MO2002
                    host.AddMonica(Compose); // MO2002
                    b.AddModule<Sample, Options>(Configure); // MO2002
                    b.ConfigureApplication(async opts => await Task.Yield()); // MO2002
                    r.Configure(async opts => await Task.Yield()); // MO2002
                    r.Configure(new Action<Options>(Configure)); // MO2002
                    r.Configure((Action<Options>?)Configure); // MO2002
                    r.Require<Sample, Options>(async dep => await Task.Yield()); // MO2002
                    r.Include<Sample, Options>(async companion => await Task.Yield()); // MO2002
                    r.ConfigureProfile("test", async opts => await Task.Yield()); // MO2002
                    r.ConfigureServices(async c => await Task.Yield()); // MO2002
                    module.Require<Sample, Options>(async opts => await Task.Yield()); // MO2002
                    discovery.Match(default!, async (c, matches) => await Task.Yield()); // MO2002
                    ScheduleStartupWork("load",
                        async () => await Task.Yield(), // MO2002
                        async () => await Task.Yield()); // MO2002
                    UseEndpoints(context, async endpoints => await Task.Yield()); // MO2002
                    new Monica.Modules.ModuleUIConsoleOption().ConfigureNavigation(async reg => await Task.Yield()); // MO2002
                }
            }
            namespace Monica.Modules
            {
                public class ModuleUIConsoleOption { public void ConfigureNavigation(Action<object> configure) { } }
            }
            """);

    [Fact]
    public Task Analyze_WhenExtensionsUseClassicOrBlockSyntax_ShouldCheckReceiverAndDelegateTypes() =>
        VerifyAsync(MODULE + """
            public static class Extensions
            {
                public static void Classic(this IMonicaBuilder builder, Action onReady, Action<Options> configure) { }
                public static void Classic(this ModuleRegistration<Sample, Options> r, Action<string> onMessage) { }
                public static void Other(this object receiver, Action a) { }
                public static void Ordinary(IMonicaBuilder builder, Action a) { }
                extension(IMonicaBuilder builder)
                {
                    public void Modern(Action<ModuleRegistration<Sample, Options>> configure) { }
                    public void OnReady(Action handler) { }
                    public void Later(Func<int, Task> a) { }
                }
                extension<TModule, TOptions>(ModuleRegistration<TModule, TOptions> registration)
                    where TModule : MonicaModule<TOptions>, new()
                    where TOptions : ModuleOptions<TModule>, new()
                {
                    public void Provider(Action<TOptions>? configure) { }
                    public void Later(Func<TOptions, ValueTask> a) { }
                }
                extension(string text) { public void Modern(Action a) { } }
                public static void Call(IMonicaBuilder b, ModuleRegistration<Sample, Options> r)
                {
                    b.Classic(async () => await Task.Yield(),
                        async options => await Task.Yield()); // MO2002
                    r.Classic(async message => await Task.Yield());
                    b.Modern(async registration => await Task.Yield()); // MO2002
                    b.OnReady(async () => await Task.Yield());
                    r.Provider(async o => await Task.Yield()); // MO2002
                    b.Later(async i => await Task.Yield());
                    r.Later(async o => await Task.Yield());
                    b.Other(async () => await Task.Yield());
                    Ordinary(b, async () => await Task.Yield());
                    "".Modern(async () => await Task.Yield());
                }
            }
            """);

    [Fact]
    public Task Analyze_WhenAsyncWorkIsOutsideComposition_ShouldAllowIt() =>
        VerifyAsync(MODULE + """
            public partial class Sample
            {
                private static void Configure(Options options) { }
                private static void Other(Action action) { }
                public void Register(IHostApplicationBuilder host, IMonicaBuilder b, WebModuleContext<Options> context)
                {
                    host.AddMonica(builder => builder.AddModule<Sample, Options>(Configure));
                    b.AddModule<Sample, Options>(o => { }).Configure(null);
                    ScheduleStartupWork("load", () => { });
                    UseEndpoints(context, endpoints => endpoints.MapGet("/", async () => await Task.Yield()));
                    Other(async () => await Task.Yield());
                }
            }
            """);

    [Fact]
    public Task Analyze_WhenCoreIsMissing_ShouldSkipEvenRecognizableApiNames() =>
        VerifyAsync("""
            using System;
            using System.Threading.Tasks;
            namespace Monica.Core.Modularity.Abstractions
            {
                public interface IMonicaBuilder { void ConfigureApplication(Action a); }
                public class Caller
                {
                    public void Run(IMonicaBuilder b) => b.ConfigureApplication(async () => await Task.Yield());
                }
            }
            """, referenceCore: false);

    private static async Task VerifyAsync(string source, bool referenceCore = true)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14));
        var references = _references.Where(r => referenceCore || Path.GetFileName(r.Display) != "Monica.Core.dll");
        var compilation = CSharpCompilation.Create("CompositionScenario", [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var cancellation = TestContext.Current.CancellationToken;
        Assert.Empty(compilation.GetDiagnostics(cancellation).Where(d => d.Severity == DiagnosticSeverity.Error));
        var diagnostics = await compilation.WithAnalyzers([new UnboundModuleStateAnalyzer(), new SynchronousCompositionAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(cancellation);

        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        var expected = tree.GetText(cancellation).Lines.Where(line => line.ToString().Contains("// MO"))
            .Select(line => (line.LineNumber, line.ToString().Split("// ")[1]));
        var actual = diagnostics.OrderBy(d => d.Location.SourceSpan.Start)
            .Select(d => (d.Location.GetLineSpan().StartLinePosition.Line, d.Id));
        Assert.Equal(expected, actual);
    }
}
