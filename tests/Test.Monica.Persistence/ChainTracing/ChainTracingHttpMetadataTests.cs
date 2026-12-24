using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution.Http;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Repository.ChainTracing;

public sealed class ChainTracingHttpMetadataTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Get_WhenApplicationEndpointQueriesDatabase_ShouldApplyHostDiagnosticPolicy(bool exposeDiagnostics)
    {
        await using var application = await new ChainTracingHttpTestApplicationFactory(exposeDiagnostics)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

        using var response = await client.GetAsync(
            "/chain-tracing", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        result.GetProperty("code").GetInt32().Should().Be(200);
        result.GetProperty("data").GetInt32().Should().Be(42);
        var metadata = result.GetProperty("metadata");
        metadata.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        if (exposeDiagnostics)
        {
            var chain = metadata.GetProperty("chain");
            chain.GetProperty("duration").GetString().Should().NotBeNullOrWhiteSpace();
            Nodes(chain).Should().Contain(node =>
                node.GetProperty("operation").GetString()!.Contains("SELECT 42", StringComparison.Ordinal));
            chain.GetProperty("durationMs").GetDouble().Should().BeGreaterThanOrEqualTo(0);
            var database = Nodes(chain).Where(node => node.TryGetProperty("database", out _)).ToArray();
            database.Select(node => node.GetProperty("database").GetProperty("phase").GetString())
                .Should().Equal("connection.open", "command.execute", "reader.consume");
            database.Should().OnlyContain(node => node.GetProperty("database").GetProperty("pendingCount").GetInt32() == 0);
            database[0].GetProperty("database").GetProperty("poolWaitMs").ValueKind.Should().Be(JsonValueKind.Null);
        }
        else
        {
            metadata.EnumerateObject().Select(property => property.Name).Should().Equal("traceId");
        }
    }

    private static async Task<IResult> ReadAsync(HttpContext http, ChainTracingHttpProbeDbContext database,
        CancellationToken cancellationToken)
    {
        var trace = http.RequestServices.GetService<IApplicationEndpointTracing>()?.Begin(http, "Probe.Read", "Probe.Read.get");
        await Task.Yield();
        var value = await database.Database.SqlQueryRaw<int>("SELECT 42 AS Value").SingleAsync(cancellationToken);
        var envelope = Result.Success(value);
        trace?.Complete(envelope);
        return envelope.GetResponse();
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
            foreach (var descendant in Nodes(child))
                yield return descendant;
        }
    }

    private sealed class ChainTracingHttpTestApplicationFactory(bool exposeDiagnostics)
        : MonicaTestApplicationFactory<ModuleChainTracing>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddJsonSerialization(options =>
            {
                options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault;
                options.EnableGlobalEnumToString = true;
                options.EnableEnumFormatValue = true;
                options.EnumTypeToIgnore = [typeof(ResultStatus)];
            });
            builder.ConfigureApplication(options => options.DebugMode = exposeDiagnostics);
            builder.AddResultEnvelope()
                .UseResultFieldNames(names => names.Status = "code");
            builder.AddChainTracing()
                .UseEndpointTracing()
                .UseEntityFrameworkCoreTracing()
                .ConfigureEndpoints(context => context.ApplicationBuilder.UseEndpoints(endpoints =>
                    endpoints.MapGet("/chain-tracing", ReadAsync)));
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddDbContext<ChainTracingHttpProbeDbContext>(options => options
                .UseSqlite("Data Source=:memory:"));
        }
    }
}

public sealed class ChainTracingHttpProbeDbContext(DbContextOptions<ChainTracingHttpProbeDbContext> options)
    : DbContext(options);
