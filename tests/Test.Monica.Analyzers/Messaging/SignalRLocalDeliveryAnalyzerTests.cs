using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Monica.Generators.Messaging;
using Xunit;

namespace Test.Monica.Analyzers.Messaging;

public sealed class SignalRLocalDeliveryAnalyzerTests
{
    [Fact]
    public async Task OnlyUnmarkedDistributedHandlersUsingTheHubLocalViewAreReported()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using System.Collections.Generic;
            using Monica.Authority.Identity.Abstractions;
            using Monica.EventBus.Abstractions.Handlers;
            using Monica.EventBus.Annotations;
            using Monica.SignalR.Abstractions;

            interface IClient : ISignalRHubContract { }
            interface IOperator : ISignalRHubOperator<IClient, ICurrentUser> { }
            class Single(IOperator hub) : IDistributedEventHandler<string>
            {
                public Task HandleEventAsync(string value, CancellationToken token)
                {
                    _ = hub.Clients.User(value);
                    _ = hub.Local.Connections;
                    return Task.CompletedTask;
                }
            }
            class Batch(IOperator hub) : IDistributedBatchEventHandler<string>
            {
                public Task HandleBatchAsync(IReadOnlyList<string> values, CancellationToken token)
                {
                    _ = hub.Local.GetUsers();
                    return Task.CompletedTask;
                }
            }
            [ReceiveOnEachInstance]
            class PerHost(IOperator hub) : IDistributedEventHandler<string>
            {
                public Task HandleEventAsync(string value, CancellationToken token)
                {
                    _ = hub.Local.Connections;
                    return Task.CompletedTask;
                }
            }
            class Derived(IOperator op) : PerHost(op)
            {
                public bool HasUser(IOperator hub) => hub.Local.IsUserOnline("user");
            }
            class Other(IOperator hub)
            {
                public object Local => hub.Local;
            }
            class Shared(Other other) : IDistributedEventHandler<string>
            {
                public Task HandleEventAsync(string value, CancellationToken token)
                {
                    _ = other.Local;
                    return Task.CompletedTask;
                }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14),
            cancellationToken: token);
        var compilation = CSharpCompilation.Create("SignalRDelivery", [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error));
        var diagnostics = await compilation.WithAnalyzers([new SignalRLocalDeliveryAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(token);
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("MO3001", diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
            Assert.Equal("hub.Local", tree.GetText(token).ToString(diagnostic.Location.SourceSpan));
        });
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Single'"));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Batch'"));
    }
}
