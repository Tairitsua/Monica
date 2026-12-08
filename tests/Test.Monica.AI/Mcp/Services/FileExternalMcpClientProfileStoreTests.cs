using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Modules;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp.Services;

public sealed class FileExternalMcpClientProfileStoreTests
{
    [Fact]
    public async Task LoadAsync_WhenFileOrParentIsMissing_ShouldNotCreateStorage()
    {
        using var files = new FileChatStorageFixture();
        var path = files.Files.GetPath("profiles.json");
        var store = CreateStore(path);
        var ct = TestContext.Current.CancellationToken;

        (await store.LoadAsync(ct)).Should().BeEmpty();
        Directory.Exists(Path.GetDirectoryName(path)!).Should().BeFalse();

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        (await store.LoadAsync(ct)).Should().BeEmpty();
        Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!).Should().BeEmpty();
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(" \r\n\t", null)]
    [InlineData("{\"Version\":1,\"Profiles\":[", null)]
    [InlineData("null", "$")]
    [InlineData("[]", "$")]
    [InlineData("42", "$")]
    [InlineData("{}", "$.Version")]
    [InlineData("""{"Version":2,"Profiles":[]}""", "$.Version")]
    [InlineData("""{"Version":1.0,"Profiles":[]}""", "$.Version")]
    [InlineData("""{"Version":"1","Profiles":[]}""", "$.Version")]
    [InlineData("""{"Version":1}""", "$.Profiles")]
    [InlineData("""{"Version":1,"Profiles":null}""", "$.Profiles")]
    [InlineData("""{"Version":1,"Profiles":{}}""", "$.Profiles")]
    [InlineData("""{"Version":1,"Profiles":[null]}""", "$.Profiles[0]")]
    [InlineData("""{"Version":1,"Profiles":[1]}""", "$.Profiles[0]")]
    [InlineData("""{"Version":1,"Profiles":[{}]}""", "$.Profiles[0].Name")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":false}]}""", "$.Profiles[0].Name")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":" " }]}""", "$.Profiles[0].Name")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a"},{"Name":" A "}]}""", "$.Profiles[1].Name")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Description":null}]}""", "$.Profiles[0].Description")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Description":1}]}""", "$.Profiles[0].Description")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Endpoint":false}]}""", "$.Profiles[0].Endpoint")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Headers":null}]}""", "$.Profiles[0].Headers")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Headers":[]}]}""", "$.Profiles[0].Headers")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Headers":{" ":"value"}}]}""", "$.Profiles[0].Headers")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Headers":{"X-Key":"one","x-key":"two"}}]}""", "$.Profiles[0].Headers")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Headers":{"X-Key":"one"," X-Key ":"two"}}]}""", "$.Profiles[0].Headers")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Headers":{"X-Key":null}}]}""", "$.Profiles[0].Headers")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Headers":{"X-Key":123}}]}""", "$.Profiles[0].Headers")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","TransportMode":"NotATransport"}]}""", "$.Profiles[0].TransportMode")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","TransportMode":99}]}""", "$.Profiles[0].TransportMode")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","TransportMode":null}]}""", "$.Profiles[0].TransportMode")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","ConnectionTimeoutSeconds":"30"}]}""", "$.Profiles[0].ConnectionTimeoutSeconds")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","ConnectionTimeoutSeconds":1.5}]}""", "$.Profiles[0].ConnectionTimeoutSeconds")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","IsAgentToolEnabled":"true"}]}""", "$.Profiles[0].IsAgentToolEnabled")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","IsEnabled":1}]}""", "$.Profiles[0].IsEnabled")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Origin":"Code"}]}""", "$.Profiles[0].Origin")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Origin":0}]}""", "$.Profiles[0].Origin")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"a","Origin":9}]}""", "$.Profiles[0].Origin")]
    public async Task Operations_WhenExistingStoreViolatesV1Contract_ShouldFailWithoutRewriting(string json, string? field)
    {
        using var files = new FileChatStorageFixture();
        var path = files.Files.GetPath("profiles.json");
        var store = CreateStore(path);
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, json, ct);
        var bytes = await File.ReadAllBytesAsync(path, ct);

        await Reject(() => store.LoadAsync(ct));
        File.Exists(path + ".lock").Should().BeFalse();
        await Reject(() => store.SaveAsync(Valid("a"), ct));
        await Reject(() => store.DeleteAsync("a", ct));
        Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Should().BeEmpty();

        async Task Reject(Func<Task> operation)
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(operation);
            error.Message.Should().Contain(path);
            if (field is not null) error.Message.Should().Contain(field);
            error.InnerException.Should().BeAssignableTo<JsonException>();
            (await File.ReadAllBytesAsync(path, ct)).Should().Equal(bytes);
        }
    }

    [Fact]
    public async Task Operations_WhenPathIsADirectory_ShouldPropagateOriginalIoFailure()
    {
        using var files = new FileChatStorageFixture();
        var path = files.Files.GetPath("profiles.json");
        var store = CreateStore(path);
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(path);

        var read = await Record.ExceptionAsync(() => store.LoadAsync(ct));
        var write = await Record.ExceptionAsync(() => store.SaveAsync(Valid("a"), ct));
        var delete = await Record.ExceptionAsync(() => store.DeleteAsync("a", ct));
        foreach (var error in new[] { read, write, delete })
            (error is IOException or UnauthorizedAccessException).Should().BeTrue();
        Directory.Exists(path).Should().BeTrue();
    }

    [Fact]
    public async Task SaveAsync_WhenSubmittedProfileIsInvalid_ShouldNotNormalizeAwayTheError()
    {
        using var files = new FileChatStorageFixture();
        var path = files.Files.GetPath("profiles.json");
        var store = CreateStore(path);
        var ct = TestContext.Current.CancellationToken;
        var valid = Valid("a");
        await store.SaveAsync(valid, ct);
        var before = await File.ReadAllBytesAsync(path, ct);
        ExternalMcpClientProfile[] invalid =
        [
            valid with { Name = " " },
            valid with { Description = " " },
            valid with { Endpoint = "invalid-endpoint" },
            valid with { TransportMode = (HttpTransportMode)99 },
            valid with { ConnectionTimeoutSeconds = 0 },
            valid with { Headers = null! },
            valid with { Headers = new() { [" "] = "value" } },
            valid with { Headers = new() { ["X-Key"] = "one", [" x-key "] = "two" } },
            valid with { Headers = new() { ["X-Key"] = null! } },
            valid with { Origin = ExternalMcpClientProfileOrigin.Code }
        ];
        foreach (var profile in invalid)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SaveAsync(profile, ct));
            (await File.ReadAllBytesAsync(path, ct)).Should().Equal(before);
        }
    }

    [Fact]
    public async Task SaveAndDeleteAsync_WhenSiblingHasInvalidConnectionValues_ShouldOnlyChangeSubmittedRow()
    {
        using var files = new FileChatStorageFixture();
        var path = files.Files.GetPath("profiles.json");
        var store = CreateStore(path);
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path,
            """
            {"Version":1,"Profiles":[
              {"Name":"A","Description":"Original","Endpoint":"https://example.invalid/mcp","TransportMode":"Sse","Origin":"User"},
              {"Name":" B ","Description":" ","Endpoint":" invalid-endpoint ","TransportMode":0,"ConnectionTimeoutSeconds":-4,
               "Headers":{" X-Key ":" token "},"Origin":1,"IsAgentToolEnabled":false,"Additional":{"Keep":true}}
            ]}
            """, ct);
        var sibling = await ReadSiblingAsync();
        var loaded = await store.LoadAsync(ct);
        loaded[0].TransportMode.Should().Be(HttpTransportMode.Sse);
        loaded[1].Name.Should().Be(" B ");
        loaded[1].Endpoint.Should().Be(" invalid-endpoint ");
        loaded[1].Description.Should().Be(" ");
        loaded[1].ConnectionTimeoutSeconds.Should().Be(-4);
        loaded[1].Headers.Should().Contain(" X-Key ", " token ");
        loaded[1].TransportMode.Should().Be((HttpTransportMode)0);
        loaded[1].Origin.Should().Be(ExternalMcpClientProfileOrigin.User);

        await store.SaveAsync(Valid(" a ") with { Description = " Updated " }, ct);
        JsonElement.DeepEquals(sibling, await ReadSiblingAsync()).Should().BeTrue();
        (await store.LoadAsync(ct)).Single(row => row.Name == "a").Description.Should().Be("Updated");

        (await store.DeleteAsync("A", ct)).Should().BeTrue();
        JsonElement.DeepEquals(sibling, await ReadSiblingAsync()).Should().BeTrue();
        (await store.DeleteAsync("b", ct)).Should().BeTrue();
        (await store.LoadAsync(ct)).Should().BeEmpty();

        async Task<JsonElement> ReadSiblingAsync()
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
            return document.RootElement.GetProperty("Profiles").EnumerateArray()
                .Single(row => row.GetProperty("Name").GetString() == " B ").Clone();
        }
    }

    [Fact]
    public async Task LoadAsync_WhenWriterLockIsHeld_ShouldReadPublishedDocumentWithoutWaiting()
    {
        using var files = new FileChatStorageFixture();
        var path = files.Files.GetPath("profiles.json");
        var store = CreateStore(path);
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync(Valid("a"), ct);
        await using var writer = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        (await store.LoadAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task SaveAsync_WhenIndependentWritersContend_ShouldPreserveBothProfiles()
    {
        using var files = new FileChatStorageFixture();
        var path = files.Files.GetPath("profiles.json");
        var first = CreateStore(path);
        var second = CreateStore(path);
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        Task saveA;
        Task saveB;
        await using (var writer = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            saveA = first.SaveAsync(Valid("a"), ct);
            saveB = second.SaveAsync(Valid("b"), ct);
            saveA.IsCompleted.Should().BeFalse();
            saveB.IsCompleted.Should().BeFalse();
        }

        await Task.WhenAll(saveA, saveB);
        (await CreateStore(path).LoadAsync(ct)).Select(row => row.Name).Should().BeEquivalentTo("a", "b");
    }

    private static ExternalMcpClientProfile Valid(string name) => new()
    {
        Name = name,
        Description = "Test profile",
        Endpoint = "https://example.invalid/mcp"
    };

    private static FileExternalMcpClientProfileStore CreateStore(string path) => new(
        Options.Create(new ModuleMcpOption { ExternalMcpClientProfileStoreFilePath = path }),
        NullLogger<FileExternalMcpClientProfileStore>.Instance);
}
