using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Xunit;

namespace Test.Monica.Configuration.EfCore;

public sealed partial class DatabaseConfigurationStorePublishTests
{
    [Fact]
    public async Task GetDefinitionPublisherStatesAsync_WhenSeveralDefinitionsAreRequested_ShouldUseOneBoundedQuery()
    {
        var databasePath = await CreateMigratedDatabaseAsync();
        var interceptor = new MetadataQueryInterceptor();
        await using var provider = CreateProvider(databasePath, interceptor);
        var store = provider.GetRequiredService<IConfigurationStore>();
        var first = CreateDefinition("Test.Publishers.Read.First");
        var second = CreateDefinition("Test.Publishers.Read.Second");
        var publisher = CreatePublisher("Service.Reader", "reader:1");
        await store.PublishAsync(
            CreatePublication(publisher, [first, second]),
            TestContext.Current.CancellationToken);
        interceptor.Clear();

        var states = await store.GetDefinitionPublisherStatesAsync(
            [first.DefinitionKey, second.DefinitionKey, "Test.Publishers.Read.Missing"],
            TestContext.Current.CancellationToken);

        interceptor.PublisherStateQueryCount.Should().Be(1);
        states[first.DefinitionKey].Should().ContainSingle(state =>
            state.PublisherKey == publisher.PublisherKey.ToUpperInvariant());
        states[second.DefinitionKey].Should().ContainSingle(state =>
            state.PublisherKey == publisher.PublisherKey.ToUpperInvariant());
        states["Test.Publishers.Read.Missing"].Should().BeEmpty();
    }

    private sealed class MetadataQueryInterceptor : DbCommandInterceptor
    {
        private int _count;
        internal int PublisherStateQueryCount => _count;
        internal void Clear() => _count = 0;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"ConfigurationDefinitionPublishers\"", StringComparison.Ordinal))
                Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
