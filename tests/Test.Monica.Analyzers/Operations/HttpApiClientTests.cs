using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.JsonSerialization.Converters;
using Monica.Core.JsonSerialization.Models;
using Monica.Core.JsonSerialization.Services;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Core.DependencyInjection.Services;
using Monica.Application.Invocation.Extensions;
using System.Net.Http.Json;
using Xunit;

namespace Test.Monica.Generators.Operations;

public sealed class HttpApiClientTests
{
    [Fact]
    public async Task CreateJsonRequestContent_WhenHostOwnsSerializerOptions_ShouldUseThoseOptions()
    {
        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        serializerOptions.Converters.Add(new DateTimeJsonConverter(DateTimeWireFormat.Iso8601WallClock));

        await using var serviceProvider = new ServiceCollection()
            .AddSingleton<IJsonSerializerOptionsProvider>(
                new JsonSerializerOptionsProvider(
                    serializerOptions,
                    DateTimeWireFormat.Iso8601WallClock))
            .BuildServiceProvider();
        var host = serviceProvider.GetRequiredService<IJsonSerializerOptionsProvider>();
        var request = new BodyRequest(
            new DateTime(2026, 7, 28, 14, 30, 0, DateTimeKind.Utc).AddTicks(1_234_567));

        using var content = JsonContent.Create(request, options: host.SerializerOptions);
        var json = await content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        json.Should().Be("{\"occurredAt\":\"2026-07-28T14:30:00.1234567\"}");
    }

    [Fact]
    public async Task HostOwnedDateTimeFormat_ShouldApplyConsistentlyToJsonBodiesAndRequestUris()
    {
        var dateTimeFormat = DateTimeWireFormat.SpaceSeparatedWallClock;
        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        serializerOptions.Converters.Add(new DateTimeJsonConverter(dateTimeFormat));

        await using var serviceProvider = new ServiceCollection()
            .AddSingleton<IJsonSerializerOptionsProvider>(
                new JsonSerializerOptionsProvider(serializerOptions, dateTimeFormat))
            .BuildServiceProvider();
        var host = serviceProvider.GetRequiredService<IJsonSerializerOptionsProvider>();
        var value = new DateTime(2026, 7, 28, 14, 30, 0).AddTicks(1_234_567);

        using var content = JsonContent.Create(new BodyRequest(value), options: host.SerializerOptions);
        var json = await content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var uri = new QueryRequest(value, [value, value.AddTicks(1)]).BuildApiRequestUri(
            "api/events",
            includeQueryString: true, host.DateTimeFormat);
        var query = QueryHelpers.ParseQuery(new Uri($"https://localhost/{uri}").Query);

        json.Should().Be("{\"occurredAt\":\"2026-07-28 14:30:00.1234567\"}");
        query["occurredAt"].ToString().Should().Be("2026-07-28 14:30:00.1234567");
        query["samples"].Should().Equal(
            "2026-07-28 14:30:00.1234567",
            "2026-07-28 14:30:00.1234568");
    }

    private sealed record BodyRequest(DateTime OccurredAt);

    private sealed record QueryRequest(DateTime OccurredAt, IReadOnlyList<DateTime> Samples);
}
