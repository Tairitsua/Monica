using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.JsonSerialization.Annotations;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.WebApi.Swagger.Abstractions;
using Monica.WebApi.Swagger.Extensions;
using Monica.WebApi.Swagger.Models;
using Xunit;

namespace Test.Monica.Web.WebApi.Swagger;

public sealed class OpenApiWireContractTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_WhenMonicaConvertersOwnTheWireFormat_ShouldDescribeSerializedPrimitivesAndEnums(bool strings)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new WireFactory(strings).CreateAsync(cancellationToken: ct);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync("V1", ct);
        var id = typeof(WireDto).FullName!.Replace('+', '.');
        var properties = document.Components!.Schemas![id].Properties!;
        Assert.Equal(JsonSchemaType.String, properties["id"].Type);
        Assert.Equal(JsonSchemaType.String | JsonSchemaType.Null, properties["optionalId"].Type);
        Assert.Equal("date-time", properties["when"].Format);
        Assert.Equal(JsonSchemaType.String | JsonSchemaType.Null, properties["optionalWhen"].Type);
        Assert.Equal("uuid", properties["optionalGuid"].Format);
        Assert.Equal(strings ? JsonSchemaType.String : JsonSchemaType.Integer, properties["mode"].Type);
        Assert.Equal(JsonSchemaType.Integer, properties["status"].Type);
        Assert.Equal(JsonSchemaType.String, properties["formatted"].Type);
        Assert.Equal("wire", properties["formatted"].Enum![0]!.GetValue<string>());
        var optional = properties["optionalFormatted"];
        Assert.True((optional.Type & JsonSchemaType.Null) == JsonSchemaType.Null ||
            optional.OneOf?.Any(item => item.Type == JsonSchemaType.Null) == true);
        Assert.Equal(JsonSchemaType.String, properties["explicitStringMode"].Type);
        Assert.Equal(nameof(WireMode.Ready), properties["explicitStringMode"].Enum![0]!.GetValue<string>());
        var names = Assert.IsType<JsonNodeExtension>(properties["mode"].Extensions!["x-enumNames"]);
        Assert.Equal(nameof(WireMode.Ready), names.Node![0]!.GetValue<string>());
        var serializer = host.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var expectedValue = JsonSerializer.SerializeToNode(WireMode.Ready, serializer);
        Assert.Equal(expectedValue!.ToJsonString(), properties["mode"].Enum![0]!.ToJsonString());

        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json", ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var schema = json.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(id).GetProperty("properties");
        Assert.Equal("string", schema.GetProperty("id").GetProperty("type").GetString());
        Assert.True(schema.GetProperty("optionalId").GetProperty("nullable").GetBoolean());
        Assert.True(schema.GetProperty("optionalWhen").GetProperty("nullable").GetBoolean());
    }

    [Fact]
    public async Task Generate_WhenEnumSummariesAreInherited_ShouldKeepDescriptionsAlignedWithNamesAndValues()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new WireFactory(false, options => options.DisableXmlDocumentation = false)
            .CreateAsync(cancellationToken: ct);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync("v1", ct);
        var properties = document.Components!.Schemas![typeof(WireDto).FullName!.Replace('+', '.')].Properties!;
        foreach (var mode in new[] { properties["mode"], properties["explicitStringMode"] })
        {
            var descriptions = Assert.IsType<JsonNodeExtension>(mode.Extensions!["x-enumDescriptions"]);
            Assert.Equal("""["Available","Awaiting input","Awaiting input","Unknown"]""", descriptions.Node!.ToJsonString());
            Assert.Equal("7 = Ready (Available)\n\n8 = Pending (Awaiting input)\n\n9 = Waiting (Awaiting input)\n\n-1 = Unknown",
                mode.Description);
        }
    }

    [Fact]
    public async Task Generate_WhenCustomEnumSourcesOverlap_ShouldIndexTheFirstNonblankSummaryAtRegistration()
    {
        var ct = TestContext.Current.CancellationToken;
        var prefix = $"F:{typeof(WireMode).FullName!.Replace('+', '.')}";
        var first = XDocument.Parse($"""
            <doc><members>
              <member name="{prefix}.Ready"><summary>First</summary></member>
              <member name="{prefix}.Pending"><summary> </summary></member>
            </members></doc>
            """);
        var second = XDocument.Parse($"""
            <doc><members>
              <member name="{prefix}.Ready"><summary>Later</summary></member>
              <member name="{prefix}.Pending"><summary>Second</summary></member>
            </members></doc>
            """);
        await using var host = await new WireFactory(false, options =>
            options.ExtendOpenApiAction = swagger => swagger.ConfigureOptions(openApi =>
            {
                openApi.AddEnumDocumentation(enums =>
                {
                    enums.DescriptionSource = ESwaggerEnumDescriptionSource.XmlComments;
                    enums.XmlNavigators = [first.CreateNavigator(), second.CreateNavigator()];
                    enums.IncludeDescriptions = false;
                });
                first.Root!.RemoveNodes();
            })).CreateAsync(cancellationToken: ct);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync("v1", ct);
        var mode = document.Components!.Schemas![typeof(WireDto).FullName!.Replace('+', '.')].Properties!["mode"];
        Assert.DoesNotContain("x-enumDescriptions", mode.Extensions!.Keys);
        Assert.Contains("7 = Ready (First)\n\n8 = Pending (Second)", mode.Description);
    }

    public enum WireMode
    {
        /// <summary>Overridden by the attribute.</summary>
        [Description("Available")]
        Ready = 7,
        /// <summary>Awaiting <c>input</c></summary>
        Pending = 8,
        /// <inheritdoc cref="Pending"/>
        Waiting = 9,
        Unknown = -1
    }

    public enum FormattedMode
    {
        [EnumFormatValue("wire")]
        Ready = 7
    }

    public sealed class WireDto
    {
        public long Id { get; set; }
        public long? OptionalId { get; set; }
        public DateTime When { get; set; }
        public DateTime? OptionalWhen { get; set; }
        public Guid? OptionalGuid { get; set; }
        public WireMode Mode { get; set; }
        public ResultStatus Status { get; set; }
        public FormattedMode Formatted { get; set; }
        public FormattedMode? OptionalFormatted { get; set; }
        [JsonConverter(typeof(JsonStringEnumConverter<WireMode>))]
        public WireMode ExplicitStringMode { get; set; }
    }

    private sealed class WireFactory(bool strings, Action<ModuleSwaggerOption>? configureSwagger = null)
        : MonicaTestApplicationFactory<OpenApiWireContractTests>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => [typeof(OpenApiWireContractTests).Assembly];

        protected override void ConfigureHost(WebApplicationBuilder builder) => builder.Services.AddEndpointsApiExplorer();

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddJsonSerialization(options =>
            {
                options.EnableGlobalEnumToString = strings;
                options.EnumTypeToIgnore = [typeof(ResultStatus)];
                options.EnableEnumFormatValue = true;
            });
            builder.AddAuthorization(a => a.For(SwaggerPermissions.View).AllowAnonymous());
            builder.AddSwagger(options =>
            {
                options.DisableXmlDocumentation = true;
                configureSwagger?.Invoke(options);
            });
            builder.AddModule<WireModule, WireOptions>();
        }
    }

    private sealed class WireModule : MonicaModule<WireOptions>, IWebHostRequiredModule
    {
        public override void ConfigureEndpoints(WebModuleContext<WireOptions> context) =>
            context.ApplicationBuilder.UseEndpoints(endpoints => endpoints.MapGet("/wire-shape", () => new WireDto()));
    }

    private sealed class WireOptions : ModuleOptions<WireModule>;
}
