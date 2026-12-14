using AwesomeAssertions;
using Monica.Generators.AutoController;
using Xunit;

namespace Test.Monica.Generators.AutoController;

public sealed class GeneratorContractValidationTests
{
    [Fact]
    public void Run_WhenPublishedEnvelopeIsNullable_ShouldReportInvalidEnvelopeInsteadOfGeneratingClient()
    {
        const string source = """
            using Monica.Core.Mediator;
            using Monica.Core.Results;
            using Monica.ApplicationModel.Annotations;

            namespace Scenario.PublishedLanguages.DomainOrdering.Requests;

            /// <summary>Uses a nullable envelope rather than a nullable payload.</summary>
            [HttpEndpoint(ApiHttpMethod.Get, "orders")]
            public sealed record QueryOrders : IRequest<Result<string>?>, IQueryRequest;
            """;

        var run = GeneratorTestHarness.Run(source, new ApiClientSourceGenerator());

        var diagnostic = Assert.Single(run.RunResult.Diagnostics, item => item.Id == "AC1017");
        diagnostic.GetMessage().Should().Contain("Result<").And.Contain(">?").And.Contain("non-nullable");
        run.GeneratedSources.Should().NotContainKey("IOrderingQueryApi.g.cs");
        run.OutputErrors.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(InvalidContractScenarios))]
    public void Run_WhenContractBoundaryIsInvalid_ShouldReportSpecificDiagnostic(
        string source,
        string expectedDiagnosticId)
    {
        var run = GeneratorTestHarness.Run(
            source,
            new HttpApiControllerSourceGenerator(),
            new ApiClientSourceGenerator());

        run.RunResult.Diagnostics.Select(static diagnostic => diagnostic.Id)
            .Should().Contain(expectedDiagnosticId);
    }

    public static TheoryData<string, string> InvalidContractScenarios => new()
    {
        { NestedPublishedRequestNamespace.Replace(".Requests.", ".RequestsExtra."), "AC1005" },
        { NestedPublishedRequestNamespace.Replace(".DomainOrdering.", ".Ordering."), "AC1005" },
        { NestedPublishedRequestNamespace.Replace("QueryPublicOrders", "QueryInternalOrders"), "AC1010" },
        { NestedPublishedRequestNamespace.Replace("public-orders", "orders"), "AC1009" },
        { NestedPublishedRequestNamespace.Replace("[HttpEndpoint", "[ApplicationOperation] [HttpEndpoint"), "AC1031" },
        { InvalidMethodSuffix.Replace("[HttpEndpoint(ApiHttpMethod.Get, \"orders\")]", "[ApplicationOperation]")
            .Replace("Scenario.PublishedLanguages.DomainOrdering.Requests", "Scenario.Local"), "AC1005" },
        { NestedPublishedRequestNamespace.Replace("public-orders", "_MoNiCa/INTERNAL/orders"), "AC1032" },
        { NestedPublishedRequestNamespace.Replace("public-orders", "~/_monica/INTERNAL/orders"), "AC1032" },
        { NestedPublishedRequestNamespace.Replace("api/v1", "_monica/internal/operations/v1"), "AC1032" },
        { NestedPublishedRequestNamespace.Replace("[HttpEndpoint(ApiHttpMethod.Get, \"orders\")]", "[ApplicationOperation]")
            .Replace("[HttpEndpoint(ApiHttpMethod.Get, \"public-orders\")]", "[ApplicationOperation]")
            .Replace("QueryPublicOrders", "QueryinternalOrders"), "AC1009" },
        { InvalidRoutePrefix, "AC1004" },
        { PublishedEnvelopeWithoutRemoteFactory, "AC1017" },
        { ReadOnlyPocoRouteProperty, "AC1018" },
        { InvalidMethodSuffix, "AC1016" }
    };

    private const string InvalidMethodSuffix = """
        using Monica.ApplicationModel.Abstractions;
        using Monica.ApplicationModel.Annotations;

        namespace Scenario.PublishedLanguages.DomainOrdering.Requests;

        /// <summary>Uses a type suffix that cannot become a method name.</summary>
        [HttpEndpoint(ApiHttpMethod.Get, "orders")]
        public sealed record Query123Orders : IQuery<string>;
        """;

    [Fact]
    public void NestedRequestsShareOneDomainContractWithoutApplicationRuntime()
    {
        var run = GeneratorTestHarness.RunProtocol("Ordering.Contracts", NestedPublishedRequestNamespace);
        run.InputCompilation.ReferencedAssemblyNames.Should().NotContain(reference => reference.Name == "Monica.Application");
        run.RunResult.Diagnostics.Should().BeEmpty();
        run.OutputErrors.Should().BeEmpty();
        run.GeneratedSources.Keys.Should().BeEquivalentTo("IOrderingQueryApi.g.cs");
        run.GeneratedSources["IOrderingQueryApi.g.cs"].Should()
            .Contain("namespace Scenario.PublishedLanguages.DomainOrdering.Contracts;")
            .And.Contain("InternalOrders(global::Scenario.PublishedLanguages.DomainOrdering.Requests.Internal.Departure.QueryInternalOrders")
            .And.Contain("PublicOrders(global::Scenario.PublishedLanguages.DomainOrdering.Requests.Public.QueryPublicOrders")
            .And.Contain("WithTransaction(global::Monica.ApplicationModel.Models.ApiTransaction transaction)");
    }

    private const string NestedPublishedRequestNamespace = """
        using Monica.ApplicationModel.Abstractions;
        using Monica.ApplicationModel.Annotations;

        [assembly: HttpApiContract("api/v1")]

        namespace Scenario.PublishedLanguages.DomainOrdering.Requests.Internal.Departure
        {
            /// <summary>Reads internal orders.</summary>
            [HttpEndpoint(ApiHttpMethod.Get, "orders")]
            public sealed record QueryInternalOrders : IQuery<string>;
        }
        namespace Scenario.PublishedLanguages.DomainOrdering.Requests.Public
        {
            /// <summary>Reads public orders.</summary>
            [HttpEndpoint(ApiHttpMethod.Get, "public-orders")]
            public sealed record QueryPublicOrders : IQuery<string>;
        }
        """;

    private const string InvalidRoutePrefix = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Monica.Core.Results;
        using Monica.Application.Abstractions;
        using Monica.ApplicationModel.Abstractions;
        using Monica.WebApi.Annotations;
        using Monica.ApplicationModel.Annotations;

        [assembly: WebApiGenerationConfig("api/v1?debug=true", DomainName = "Ordering")]

        /// <summary>Uses an invalid route prefix.</summary>
        [HttpEndpoint(ApiHttpMethod.Get, "orders")]
        public sealed record QueryInvalidPrefix : IQuery<string>;

        public sealed class QueryHandlerInvalidPrefix
            : ApplicationRequestHandler<QueryInvalidPrefix, Result<string>>
        {
            public override Task<Result<string>> Handle(
                QueryInvalidPrefix request,
                CancellationToken cancellationToken) => throw new NotImplementedException();
        }
        """;

    private const string PublishedEnvelopeWithoutRemoteFactory = """
        using System.Dynamic;
        using Monica.Core.Mediator;
        using Monica.Core.Results;
        using Monica.Core.Results.Abstractions;
        using Monica.WebApi.Annotations;
        using Monica.ApplicationModel.Annotations;

        [assembly: WebApiGenerationConfig("api/v1", DomainName = "Ordering")]

        namespace Scenario.Results
        {
            public sealed record CustomEnvelope(string Data) : IResultEnvelope
            {
                public string? Message { get; set; }
                public ResultStatus Status { get; set; }
                public ExpandoObject? Metadata { get; set; }
            }
        }

        namespace Scenario.PublishedLanguages.DomainOrdering.Requests
        {
            /// <summary>Uses a custom envelope without a remote failure factory.</summary>
            [HttpEndpoint(ApiHttpMethod.Get, "orders")]
            public sealed record QueryOrders : IRequest<global::Scenario.Results.CustomEnvelope>, global::Monica.Core.Mediator.IQueryRequest;
        }
        """;

    private const string ReadOnlyPocoRouteProperty = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Monica.Core.Results;
        using Monica.Application.Abstractions;
        using Monica.ApplicationModel.Abstractions;
        using Monica.WebApi.Annotations;
        using Monica.ApplicationModel.Annotations;

        [assembly: WebApiGenerationConfig("api/v1", DomainName = "Ordering")]

        /// <summary>Exposes a route property that model binding cannot update.</summary>
        [HttpEndpoint(ApiHttpMethod.Get, "orders/{Id}")]
        public sealed class QueryReadOnlyOrder : IQuery<string>
        {
            public QueryReadOnlyOrder(long value)
            {
                Id = value;
            }

            public long Id { get; }
        }

        public sealed class QueryHandlerReadOnlyOrder
            : ApplicationRequestHandler<QueryReadOnlyOrder, Result<string>>
        {
            public override Task<Result<string>> Handle(
                QueryReadOnlyOrder request,
                CancellationToken cancellationToken) => throw new NotImplementedException();
        }
        """;
}
