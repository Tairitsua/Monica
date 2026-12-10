using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.WebApi.UI.UISwagger.Models;
using Monica.WebApi.UI.UISwagger.Services;
using Xunit;

namespace Test.Monica.UI.WebApi.Swagger.Services;

public sealed class SwaggerWorkbenchSessionTests
{
    [Fact]
    public void GetDraft_WhenDocumentsShareAnOperationKey_ShouldKeepIndependentDraftsAndResponseVersions()
    {
        var session = new SwaggerWorkbenchSession(Options.Create(new ModuleSwaggerUIOption()));
        var op = new SwaggerOperationModel("key", "POST", "/operation", null, null, null, [], false, false,
            [], new SwaggerRequestBody(null, false, [new("application/json", new SwaggerSchemaModel { Type = "object" }, null)]), [], []);
        var first = session.GetDraft("a", op);
        var second = session.GetDraft("b", op);
        var atSend = first.Version;
        session.SetSnapshot("a", op.OperationKey, new SwaggerExecutionSnapshot(atSend, new SwaggerHttpResult(Status: 200, BodyText: "{}", DownloadToken: "blob")));
        first.ChangeBody("{\"changed\":true}");
        Assert.True(first.Version > atSend);
        Assert.Equal("{}", second.Body);
        Assert.Equal(atSend, session.GetSnapshot("a", op.OperationKey)!.DraftVersion);
        Assert.Null(session.GetSnapshot("b", op.OperationKey));

        session.RetireBrowserTokens(new HashSet<string> { "blob" });
        Assert.Null(session.GetSnapshot("a", op.OperationKey)!.Result.DownloadToken);
        Assert.Equal("{}", session.GetSnapshot("a", op.OperationKey)!.Result.BodyText);
        var beforeServer = first.Version;
        session.SetServer("a", 1);
        Assert.True(first.Version > beforeServer);
        Assert.Equal(0, session.GetServer("b"));
    }

    [Fact]
    public void SetCredentialsBatch_AndClearCredentials_ShouldUpdateAllTargetedDocumentsAndBumpDraftVersions()
    {
        var session = new SwaggerWorkbenchSession(Options.Create(new ModuleSwaggerUIOption()));
        var op = new SwaggerOperationModel("key", "GET", "/items", null, null, null, [], false, false, [], null, [], [["Bearer"]]);
        var draftA = session.GetDraft("doc-a", op);
        var draftB = session.GetDraft("doc-b", op);
        var draftC = session.GetDraft("doc-c", op);
        var beforeA = draftA.Version;
        var beforeB = draftB.Version;
        var beforeC = draftC.Version;

        session.SetCredentialsBatch(["doc-a", "doc-b"], "Bearer", new SwaggerAuthCredential("token-123"));

        Assert.True(session.HasAuthorization("doc-a"));
        Assert.True(session.HasAuthorization("doc-b"));
        Assert.False(session.HasAuthorization("doc-c"));
        Assert.True(session.HasOperationAuthorization("doc-a", op));
        Assert.True(draftA.Version > beforeA);
        Assert.True(draftB.Version > beforeB);
        Assert.Equal(beforeC, draftC.Version);

        session.ClearCredentials(["doc-a", "doc-b"]);

        Assert.False(session.HasAuthorization("doc-a"));
        Assert.False(session.HasAuthorization("doc-b"));
    }

    [Fact]
    public void PreferredMedia_WhenTextPlainPrecedesApplicationJson_ShouldSelectApplicationJson()
    {
        var media = SwaggerRequestDraft.PreferredMedia(
        [
            new("text/plain", new SwaggerSchemaModel { Type = "string" }, null),
            new("application/json", new SwaggerSchemaModel { Type = "object" }, null),
            new("text/json", new SwaggerSchemaModel { Type = "object" }, null)
        ]);

        Assert.Equal("application/json", media?.ContentType);
    }
}

