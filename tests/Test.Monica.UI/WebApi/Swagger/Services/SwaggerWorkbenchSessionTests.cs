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
}

