using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.Core;
using Monica.Core.Modularity.Extensions;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.Core.XmlDocumentation.Services;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Modularity;

public sealed class XmlDocumentationGenericHostTests
{
    [Fact]
    public void ClearCache_WhenTypeAndMethodShareADocument_ShouldRefreshBothLookups()
    {
        var service = new XmlDocumentationService(NullLogger<XmlDocumentationService>.Instance);
        var type = typeof(IXmlDocumentationService);
        var method = type.GetMethod(nameof(IXmlDocumentationService.ClearCache))!;
        var summary = service.GetTypeDocumentation(type);
        summary.Should().NotBeNullOrEmpty();
        service.GetMethodDocumentation(method)!.Summary.Should().NotBeNullOrEmpty();
        var document = service.GetCachedDocuments().Single().Document;

        service.ClearCache();

        service.GetCachedDocuments().Should().BeEmpty();
        service.GetTypeDocumentation(type).Should().Be(summary);
        service.GetCachedDocuments().Single().Document.Should().NotBeSameAs(document);
    }

    [Fact]
    public void Build_WhenUsingGenericHost_ShouldRetainXmlDocumentationServices()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddXmlDocumentation();
        });

        using var host = builder.Build();
        var application = host.Services.GetRequiredService<MonicaApplication>();

        host.Services.GetRequiredService<IXmlDocumentationService>().Should().NotBeNull();
        application.Modules.RuntimeSnapshots.Should().ContainSingle(snapshot =>
            snapshot.ModuleType == typeof(ModuleXmlDocumentation)
            && !snapshot.IsWebModule
            && !snapshot.RequiresWebHost);
    }
}
