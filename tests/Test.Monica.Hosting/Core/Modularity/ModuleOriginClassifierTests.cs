using Monica.Core.Modularity.Diagnostics.Models;
using Xunit;

namespace Test.Monica.Core.Modularity;

public sealed class ModuleOriginClassifierTests
{
    [Theory]
    [InlineData("Monica.Core", "Monica.Modules", ModuleOrigin.Framework)]
    [InlineData("Monica.App.Hosting", "Acme.Monica.App.Modules", ModuleOrigin.Custom)]
    [InlineData("Platform.Infrastructure", "Platform.Infrastructure.Modules", ModuleOrigin.Custom)]
    [InlineData("Platform.Infrastructure", "Monica.Modules", ModuleOrigin.Custom)]
    [InlineData("Acme.Monica.Ocr2.UI", "Acme.Monica.Ocr2.UI.Modules", ModuleOrigin.Ecosystem)]
    [InlineData("Acme.Monica.Ocr", "Acme.Monica.Other.Modules", ModuleOrigin.Custom)]
    [InlineData("Acme.Monica.2D", "Acme.Monica.2D.Modules", ModuleOrigin.Custom)]
    [InlineData("Acme.Monica", "Acme.Monica.Modules", ModuleOrigin.Custom)]
    [InlineData("MONICA.Monica.Foo", "MONICA.Monica.Foo.Modules", ModuleOrigin.Custom)]
    [InlineData("Monica.Core", null, ModuleOrigin.Custom)]
    public void Classify_WhenInspectingAModule_ShouldRequireBothNamingConventions(
        string assemblyName, string? moduleNamespace, ModuleOrigin expected)
    {
        Assert.Equal(expected, ModuleOriginClassifier.Classify(assemblyName, moduleNamespace));
    }
}
