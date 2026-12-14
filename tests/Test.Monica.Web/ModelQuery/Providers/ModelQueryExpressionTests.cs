using System.Globalization;
using System.Linq.Expressions;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Tool.Annotations;
using Monica.ApplicationModel.ModelQuery.Annotations;
using Monica.WebApi.ModelQuery.Abstractions;
using Monica.WebApi.ModelQuery.Exceptions;
using Monica.WebApi.ModelQuery.Models;
using Test.Monica.WebApi.ModelQuery.Abstractions;
using Xunit;

namespace Test.Monica.WebApi.ModelQuery.Providers;

public sealed class ModelQueryExpressionTests(ModelQueryTestApplicationFactory factory)
    : IClassFixture<ModelQueryTestApplicationFactory>
{
    [Theory]
    [InlineData("A = \"true\"|B = \"true\"&C = \"true\"", false)]
    [InlineData("A = \"true\" | (B = \"true\" & C = \"true\")", true)]
    [InlineData("A = \"true\" || B = \"true\" && C = \"true\"", true)]
    [InlineData("A = \"true\" OrElse B = \"true\" AndAlso C = \"true\"", true)]
    [InlineData("A = \"true\" | B = \"true\" and C = \"true\"", false)]
    [InlineData("not (A = \"true\" or B = \"true\")", false)]
    [InlineData("!A = \"true\" or not B = \"true\"", true)]
    [InlineData("not !A = \"true\"", true)]
    public async Task ParseFilter_WhenBooleanOperatorsAreMixed_ShouldPreserveTheirPrecedence(string filter, bool expected)
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<BooleanModel>>();
        BooleanModel[] source = [new() { A = true }];
        var parsed = query.ParseFilter(filter);

        Assert.Equal(expected, query.CompileFilter(parsed)(source[0]));
        Assert.Equal(expected, query.ApplyFilter(source, parsed).Any());
        Assert.Equal(expected, query.ApplyFilter(source.AsQueryable(), parsed).Any());
    }

    [Theory]
    [InlineData("")]
    [InlineData("A = \"true\" and")]
    [InlineData("(A = \"true\"")]
    [InlineData("A = \"true\" )")]
    [InlineData("A = \"true\" B = \"true\"")]
    [InlineData("A = \"true\" | | B = \"true\"")]
    public async Task ParseFilter_WhenSyntaxIsMalformed_ShouldRejectBeforeExecution(string filter)
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<BooleanModel>>();
        Assert.Throws<ModelQueryNormalizationException>(() => query.ParseFilter(filter));
    }

    [Fact]
    public async Task ApplyFilter_WhenLegacyOperatorsAreMixed_ShouldEmitNonShortCircuitNodes()
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<BooleanModel>>();
        BooleanModel[] source = [];
        var bitwise = query.ApplyFilter(source.AsQueryable(), "A = \"true\" | B = \"true\" & C = \"true\"");
        var logical = query.ApplyFilter(source.AsQueryable(), "A = \"true\" || B = \"true\" && C = \"true\"");

        var bitwiseBody = Assert.IsAssignableFrom<BinaryExpression>(GetPredicate(bitwise).Body);
        Assert.Equal(ExpressionType.And, bitwiseBody.NodeType);
        Assert.Equal(ExpressionType.Or, bitwiseBody.Left.NodeType);
        var logicalBody = Assert.IsAssignableFrom<BinaryExpression>(GetPredicate(logical).Body);
        Assert.Equal(ExpressionType.OrElse, logicalBody.NodeType);
        Assert.Equal(ExpressionType.AndAlso, logicalBody.Right.NodeType);
    }

    [Theory]
    [InlineData("Number > \"1\"", 2, 3)]
    [InlineData("Number >= \"2\" and Number <= \"3\"", 2)]
    [InlineData("Number < \"2\"", 1)]
    [InlineData("Number in \"1,4\"", 1, 3)]
    [InlineData("Number in \"2\"", 2)]
    [InlineData("Number in \",\"")]
    [InlineData("Number is \"null\"", 0)]
    [InlineData("Number is \"NOT EMPTY\"", 1, 2, 3)]
    [InlineData("State in \"Pending,Done\"", 1, 3)]
    [InlineData("State is \"empty\"", 0)]
    [InlineData("State is \"not empty\"", 1, 2, 3)]
    [InlineData("State = \"Running\"", 2)]
    [InlineData("State >= \"Running\"", 2, 3)]
    [InlineData("State like \"queued\"", 1)]
    [InlineData("State like \"not-a-state\"")]
    [InlineData("State notlike \"not-a-state\"", 0, 1, 2, 3)]
    public async Task ApplyFilter_WhenValuesAreNullable_ShouldLiftComparisonsAndMembership(string filter, params int[] expected)
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<NullableModel>>();
        NullableModel[] source = [new(), new() { Number = 1, State = SampleState.Pending },
            new() { Number = 2, State = SampleState.Running }, new() { Number = 4, State = SampleState.Done }];
        var rows = expected.Select(index => source[index]);
        var parsed = query.ParseFilter(filter);

        Assert.Equal(rows, query.ApplyFilter(source, parsed));
        Assert.Equal(rows, query.ApplyFilter(source.AsQueryable(), parsed));
    }

    [Theory]
    [InlineData("State is \"not null\" && State != \"\"", "State is \"not empty\"")]
    [InlineData("State is \"null\" || State = \"\"", "State is \"empty\"")]
    public async Task ParseFilter_WhenComparingAnEnumToEmptyText_ShouldIdentifyTheFieldAndSuggestAnEmptyTest(
        string filter, string suggestion)
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<NullableModel>>();

        var error = Assert.Throws<ModelQueryNormalizationException>(() => query.ParseFilter(filter));

        Assert.Contains(nameof(SampleState), error.Message);
        Assert.Contains(suggestion, error.Message);
    }

    [Fact]
    public async Task ApplyFilter_WhenScalarFuzzyValuesAreNullable_ShouldGuardBeforeStringConversion()
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<NullableModel>>();
        NullableModel[] source = [new(), new() { Number = 12, Time = new TimeOnly(13, 45) },
            new() { Number = 3, Time = new TimeOnly(9, 30) }];
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Assert.Same(source[1], Assert.Single(query.ApplyFilter(source, "Number like \"2\"")));
            Assert.Same(source[1], Assert.Single(query.ApplyFilter(source, "Time like \"13\"")));
        }
        finally
        {
            CultureInfo.CurrentCulture = oldCulture;
        }
    }

    [Fact]
    public async Task ApplyFilter_WhenCollectionsAreNestedOrMissing_ShouldNegateTheEntireAnyPredicate()
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<CollectionRoot>>();
        CollectionRoot[] source =
        [
            new(),
            new() { Groups = [], Numbers = [] },
            new() { Groups = [new() { Children = null }], Numbers = [null] },
            new() { Groups = [new() { Children = [new() { Label = "target" }, new() { Label = "other" }] }], Numbers = [1, null] },
            new() { Groups = [new() { Children = [new() { Label = "other" }] }], Numbers = [3] }
        ];

        Assert.Same(source[3], Assert.Single(query.ApplyFilter(source, "Groups.Children.Label = \"target\"")));
        Assert.Same(source[3], Assert.Single(query.ApplyFilter(source.AsQueryable(), "Groups.Children.Label = \"target\"")));
        Assert.Same(source[3], Assert.Single(query.ApplyFilter(source, "Groups.Children.Label like \"tar\"")));
        Assert.Equal(new[] { source[0], source[1], source[2], source[4] },
            query.ApplyFilter(source, "Groups.Children.Label notlike \"tar\""));
        Assert.Same(source[3], Assert.Single(query.ApplyFilter(source, "Numbers in \"1,2\"")));
        Assert.Same(source[3], Assert.Single(query.ApplyFilter(source.AsQueryable(), "Numbers in \"1,2\"")));
        Assert.Throws<ModelQueryNormalizationException>(() =>
            query.SelectFields(source.AsQueryable(), FieldSelection.Include("Groups.Children.Label")));
    }

    [Theory]
    [InlineData("Parent.Detail.Label = \"target\"", 4)]
    [InlineData("Parent.Detail.Label != \"other\"", 2, 3, 4)]
    [InlineData("Parent.Detail.Label like \"tar\"", 4)]
    [InlineData("Parent.Detail.Label is \"empty\"", 0, 1, 2, 3)]
    [InlineData("Parent.Detail.Label is \"  NoT EmPtY  \"", 4)]
    [InlineData("Parent.Detail.Label is \"null\"", 0, 1, 2)]
    [InlineData("Parent.Detail.Label is \"not null\"", 3, 4)]
    [InlineData("Parent.Detail.Number >= \"2\"", 4)]
    [InlineData("Parent.Detail.Number is \"empty\"", 0, 1, 2)]
    [InlineData("Parent.Detail.RequiredNumber is \"null\"")]
    [InlineData("Parent.Detail.RequiredNumber is \"not null\"", 2, 3, 4)]
    public async Task CompileFilter_WhenIntermediateReferencesAreNull_ShouldEvaluateWithoutDereferencingThem(string filter, params int[] expected)
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<ReferenceRoot>>();
        ReferenceRoot[] source = [new(), new() { Parent = new() }, new() { Parent = new() { Detail = new() } },
            new() { Parent = new() { Detail = new() { Label = "", Number = 1 } } },
            new() { Parent = new() { Detail = new() { Label = "target", Number = 2 } } }];

        var predicate = query.CompileFilter(filter);
        Assert.Equal(expected.Select(index => source[index]), source.Where(predicate));
    }

    [Theory]
    [InlineData("alpha|beta&gamma", 0, 2)]
    [InlineData("(alpha|beta)&!gamma", 0, 1)]
    [InlineData("alpha|(!beta&gamma)", 0, 3)]
    [InlineData("alp%", 0)]
    public async Task ApplyFilter_WhenExpLikeCombinesPatterns_ShouldRespectGroupingAndLiteralWildcards(string pattern, params int[] expected)
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<TextModel>>();
        TextModel[] source = [new() { Name = "alpha" }, new() { Name = "beta" }, new() { Name = "beta gamma" }, new() { Name = "gamma" }];

        Assert.Equal(expected.Select(index => source[index]), query.ApplyFilter(source, $"Name explike \"{pattern}\""));
        Assert.Equal(expected.Select(index => source[index]), query.ApplyFilter(source, row => row.Name, EFieldConditions.ExpLike, pattern));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("alpha|")]
    [InlineData("|beta")]
    [InlineData("alpha&&beta")]
    [InlineData("()")]
    [InlineData("(alpha|beta")]
    [InlineData("alpha(beta)")]
    [InlineData("!")]
    public async Task ApplyFilter_WhenExpLikeIsMalformed_ShouldThrowGenerationException(string pattern)
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<TextModel>>();
        TextModel[] source = [];
        var filter = $"Name explike \"{pattern}\"";
        Assert.Throws<ModelQueryExpressionGenerationException>(() => query.CompileFilter(filter));
        Assert.Throws<ModelQueryExpressionGenerationException>(() => query.ApplyFilter(source.AsQueryable(), filter));
        Assert.Throws<ModelQueryExpressionGenerationException>(() => query.ApplyFilter(source, row => row.Name, EFieldConditions.ExpLike, pattern));
    }

    [Fact]
    public async Task CompileFilter_WhenIsConditionIsInvalid_ShouldThrowGenerationException()
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<TextModel>>();
        Assert.Throws<ModelQueryExpressionGenerationException>(() => query.CompileFilter("Name is \"present\""));
    }

    [Fact]
    public async Task ApplyFilter_WhenExpressionSeparatorsAreCustomized_ShouldUseTheHostOptions()
    {
        await using var host = await new CustomSyntaxFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var numbers = host.Services.GetRequiredService<IModelQuery<NullableModel>>();
        NullableModel[] source = [new() { Number = 1 }, new() { Number = 2 }, new() { Number = 3 }];
        Assert.Equal(new[] { source[0], source[2] }, numbers.ApplyFilter(source, "Number in \"1;3\""));
        Assert.Equal(new[] { source[0], source[2] }, numbers.ApplyFilter(source.AsQueryable(), "Number in \"1;3\""));

        var text = host.Services.GetRequiredService<IModelQuery<TextModel>>();
        TextModel[] names = [new() { Name = "alpha" }, new() { Name = "beta" }, new() { Name = "beta gamma" }, new() { Name = "a,b" }];
        Assert.Equal(new[] { names[0], names[1] }, text.ApplyFilter(names, "Name explike \"(alpha||beta)&&~gamma\""));
        Assert.Same(names[3], Assert.Single(text.ApplyFilter(names, "Name in \"a,b\"")));
    }

    [Fact]
    public async Task SelectFields_WhenComposed_ShouldExposeNamedMemberInitAndReuseTheProjectionType()
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<NullableModel>>();
        NullableModel[] source = [new() { Number = 1, State = SampleState.Pending }];
        var selection = FieldSelection.Include("State", "Number");

        var projected = query.SelectFields(source.AsQueryable(), selection);
        var call = Assert.IsAssignableFrom<MethodCallExpression>(projected.Expression);
        Assert.Equal(typeof(Queryable), call.Method.DeclaringType);
        Assert.Equal(nameof(Queryable.Select), call.Method.Name);
        var quote = Assert.IsAssignableFrom<UnaryExpression>(call.Arguments[1]);
        Assert.Equal(ExpressionType.Quote, quote.NodeType);
        var init = Assert.IsAssignableFrom<MemberInitExpression>(Assert.IsAssignableFrom<LambdaExpression>(quote.Operand).Body);
        Assert.Equal(new[] { "State", "Number" }, init.Bindings.Select(binding => binding.Member.Name));
        var memory = Assert.Single(query.SelectFields(source, selection).Cast<object>());
        Assert.Equal(projected.ElementType, memory.GetType());
        Assert.Equal(Assert.Single(projected.Cast<object>()), memory);
    }

    [Fact]
    public async Task ApplyFilterAndSelectFields_WhenClrNamesDifferOnlyByCase_ShouldBindTheResolvedPropertiesExactly()
    {
        await using var host = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<CaseSensitiveModel>>();
        CaseSensitiveModel[] source = [new() { Value = 7, value = "target" }];
        const string filter = "upper = \"7\" && lower = \"target\"";
        Assert.Same(source[0], Assert.Single(query.ApplyFilter(source, filter)));
        var projection = query.SelectFields(source.AsQueryable(), FieldSelection.Include("upper", "lower"));
        var row = Assert.Single(projection.Cast<object>());
        Assert.Equal(7, projection.ElementType.GetProperty("Value")!.GetValue(row));
        Assert.Equal("target", projection.ElementType.GetProperty("value")!.GetValue(row));
    }

    private static LambdaExpression GetPredicate(IQueryable query) =>
        (LambdaExpression)((UnaryExpression)((MethodCallExpression)query.Expression).Arguments[1]).Operand;

    private sealed class CustomSyntaxFactory : MonicaTestApplicationFactory<ModuleModelQuery>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder) => builder.AddModelQuery();

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.Configure<ModelQueryExpressionOptions>(options =>
            {
                options.FilterMultiSeparator = ";";
                options.ExpLikeAnd = "&&";
                options.ExpLikeOr = "||";
                options.ExpLikeNot = "~";
            });
        }
    }

    public sealed class BooleanModel
    {
        public bool A { get; init; }
        public bool B { get; init; }
        public bool C { get; init; }
    }

    public sealed class NullableModel
    {
        public int? Number { get; init; }
        public SampleState? State { get; init; }
        public TimeOnly? Time { get; init; }
    }

    public enum SampleState
    {
        [EnumAlias("queued")] Pending,
        Running,
        Done
    }

    public sealed class CollectionRoot
    {
        public List<CollectionGroup>? Groups { get; init; }
        public List<int?>? Numbers { get; init; }
    }

    public sealed class CollectionGroup
    {
        public CollectionChild[]? Children { get; init; }
    }

    public sealed class CollectionChild
    {
        public string? Label { get; init; }
    }

    public sealed class ReferenceRoot
    {
        public ReferenceParent? Parent { get; init; }
    }

    public sealed class ReferenceParent
    {
        public ReferenceDetail? Detail { get; init; }
    }

    public sealed class ReferenceDetail
    {
        public string? Label { get; init; }
        public int? Number { get; init; }
        public int RequiredNumber { get; init; }
    }

    public sealed class TextModel
    {
        public string Name { get; init; } = string.Empty;
    }

    public sealed class CaseSensitiveModel
    {
        [QueryField(QueryNames = new[] { "upper" })] public int Value { get; init; }
        [QueryField(QueryNames = new[] { "lower" })] public string value { get; init; } = string.Empty;
    }
}
