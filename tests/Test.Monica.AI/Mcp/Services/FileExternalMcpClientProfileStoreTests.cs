using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Modules;

namespace Test.Monica.AI.Mcp.Services;

public sealed class FileExternalMcpClientProfileStoreTests
{
    // A write that stopped midway leaves a document that still holds recoverable profile data.
    private const string DAMAGED_DOCUMENT = """
        {
          "Version": 1,
          "Profiles": [
            {
              "Name": "kept-client",
              "Description": "External client kept-client",
              "Endpoint": "https://kept-client.example/mcp",
              "TransportMode": "AutoDetect",
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n")]
    public async Task LoadAsync_WhenStoreHasNoContent_ShouldReturnEmptyList(string? content)
    {
        using var directory = new StoreDirectory();
        if (content is not null)
        {
            await File.WriteAllTextAsync(directory.StorePath, content, TestContext.Current.CancellationToken);
        }

        var profiles = await directory.CreateStore().LoadAsync(TestContext.Current.CancellationToken);

        profiles.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_WhenStoreFileIsMissing_ShouldCreateAReadableStore()
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        var store = directory.CreateStore();

        await store.SaveAsync(Profile("first-client"), ct);

        var profiles = await store.LoadAsync(ct);
        profiles.Should().ContainSingle().Which.Name.Should().Be("first-client");
        Directory.GetFiles(directory.DirectoryPath).Should().Equal([directory.StorePath]);
    }

    [Fact]
    public async Task SaveAsync_WhenReplacingAnExistingStore_ShouldPublishOneCompleteDocumentWithoutTemporaryFiles()
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        var store = directory.CreateStore();
        await store.SaveAsync(Profile("alpha"), ct);

        await store.SaveAsync(Profile("beta"), ct);

        Directory.GetFiles(directory.DirectoryPath).Should().Equal([directory.StorePath]);
        var payload = JsonSerializer.Deserialize<ExternalMcpClientProfileStorePayload>(
            await File.ReadAllTextAsync(directory.StorePath, ct), JsonOptions);
        payload!.Profiles.Select(static profile => profile.Name).Should().Equal(["alpha", "beta"]);
    }

    [Fact]
    public async Task SaveAsync_WhenStoreFileCannotBeReplaced_ShouldFailWithoutLeavingTemporaryFiles()
    {
        // Occupying the store path with a directory is the portable way to make the final replacement fail
        // after the temporary document has been written.
        using var directory = new StoreDirectory();
        Directory.CreateDirectory(directory.StorePath);
        var ct = TestContext.Current.CancellationToken;

        Func<Task> save = () => directory.CreateStore().SaveAsync(Profile("alpha"), ct);

        (await save.Should().ThrowAsync<Exception>()).Which.Should().NotBeOfType<OperationCanceledException>();
        Directory.GetFileSystemEntries(directory.DirectoryPath).Should().Equal([directory.StorePath]);
        Directory.GetFileSystemEntries(directory.StorePath).Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAsync_WhenProfileNameMatchesAnExistingProfile_ShouldReplaceItAndKeepTheOthers()
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        var store = directory.CreateStore();
        await store.SaveAsync(Profile("alpha"), ct);
        await store.SaveAsync(Profile("kept-client"), ct);

        await store.SaveAsync(Profile("kept-client") with { Description = "Updated description" }, ct);

        var profiles = await store.LoadAsync(ct);
        profiles.Should().HaveCount(2).And.Contain(profile => profile.Name == "alpha");
        profiles.Should().ContainSingle(profile => profile.Name == "kept-client")
            .Which.Description.Should().Be("Updated description");
    }

    [Fact]
    public async Task DeleteAsync_WhenProfileNameMatchesAnExistingProfile_ShouldRemoveItAndKeepTheOthers()
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        var store = directory.CreateStore();
        await store.SaveAsync(Profile("alpha"), ct);
        await store.SaveAsync(Profile("removed-client"), ct);

        var deleted = await store.DeleteAsync("removed-client", ct);

        deleted.Should().BeTrue();
        (await store.LoadAsync(ct)).Should().ContainSingle().Which.Name.Should().Be("alpha");
    }

    [Fact]
    public async Task DeleteAsync_WhenNoProfileMatches_ShouldReturnFalseAndLeaveTheStoreUnchanged()
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        var store = directory.CreateStore();
        await store.SaveAsync(Profile("alpha"), ct);
        var before = await File.ReadAllTextAsync(directory.StorePath, ct);

        var deleted = await store.DeleteAsync("missing-client", ct);

        deleted.Should().BeFalse();
        (await File.ReadAllTextAsync(directory.StorePath, ct)).Should().Be(before);
    }

    [Fact]
    public async Task LoadAsync_WhenStoreFileIsUnparseable_ShouldFailNamingTheFileUntilItIsRemoved()
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(directory.StorePath, DAMAGED_DOCUMENT, ct);
        var store = directory.CreateStore();

        Func<Task> load = () => store.LoadAsync(ct);

        var failure = (await load.Should().ThrowAsync<InvalidDataException>()).Which;
        failure.Message.Should().Contain(directory.StorePath);
        failure.InnerException.Should().BeOfType<JsonException>();
        (await File.ReadAllTextAsync(directory.StorePath, ct)).Should().Be(DAMAGED_DOCUMENT);

        // Removing the file is the documented recovery: the same store instance is usable again without a restart.
        File.Delete(directory.StorePath);
        (await store.LoadAsync(ct)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("kept-client")]
    [InlineData("new-client")]
    public async Task SaveAsync_WhenStoreFileIsUnparseable_ShouldRejectAndLeaveTheFileUntilItIsRemoved(string name)
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(directory.StorePath, DAMAGED_DOCUMENT, ct);
        var store = directory.CreateStore();

        Func<Task> save = () => store.SaveAsync(Profile(name), ct);

        var failure = (await save.Should().ThrowAsync<InvalidDataException>()).Which;
        failure.Message.Should().Contain(directory.StorePath);
        failure.InnerException.Should().BeOfType<JsonException>();
        (await File.ReadAllTextAsync(directory.StorePath, ct)).Should().Be(DAMAGED_DOCUMENT);
        Directory.GetFiles(directory.DirectoryPath).Should().Equal([directory.StorePath]);

        // The rejected save released the store: once the file is removed, the same instance accepts the save.
        File.Delete(directory.StorePath);
        await save.Should().NotThrowAsync();
        (await store.LoadAsync(ct)).Should().ContainSingle().Which.Name.Should().Be(name);
    }

    [Fact]
    public async Task DeleteAsync_WhenStoreFileIsUnparseable_ShouldRejectAndLeaveTheFileUntouched()
    {
        using var directory = new StoreDirectory();
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(directory.StorePath, DAMAGED_DOCUMENT, ct);

        Func<Task> delete = () => directory.CreateStore().DeleteAsync("kept-client", ct);

        var failure = (await delete.Should().ThrowAsync<InvalidDataException>()).Which;
        failure.Message.Should().Contain(directory.StorePath);
        failure.InnerException.Should().BeOfType<JsonException>();
        (await File.ReadAllTextAsync(directory.StorePath, ct)).Should().Be(DAMAGED_DOCUMENT);
        Directory.GetFiles(directory.DirectoryPath).Should().Equal([directory.StorePath]);
    }

    private static ExternalMcpClientProfile Profile(string name) => new()
    {
        Name = name,
        Description = $"External client {name}",
        Endpoint = $"https://{name}.example/mcp"
    };

    private sealed class StoreDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("monica-ai-mcp-profiles-");

        public string DirectoryPath => _directory.FullName;

        public string StorePath => Path.Combine(_directory.FullName, "external_mcp_clients.json");

        public FileExternalMcpClientProfileStore CreateStore() => new(
            Options.Create(new ModuleMcpOption { ExternalMcpClientProfileStoreFilePath = StorePath }),
            NullLogger<FileExternalMcpClientProfileStore>.Instance);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
