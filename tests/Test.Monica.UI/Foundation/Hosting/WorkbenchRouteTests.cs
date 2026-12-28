using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyModel;
using Monica.UI.Routing;
using Xunit;

namespace Test.Monica.UI.Hosting;

public sealed class WorkbenchRouteTests
{
    [Fact]
    public void BuiltInWorkbenches_EachTemplateHasOneOwnerAndOnePublicName()
    {
        var templates = typeof(WorkbenchRoutes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => Assert.IsType<string>(field.GetRawConstantValue()))
            .Order().ToArray();
        var routes = DependencyContext.Default!.RuntimeLibraries
            .Where(library => library.Name.StartsWith("Monica.", StringComparison.Ordinal)
                && library.Name.EndsWith(".UI", StringComparison.Ordinal))
            .SelectMany(library => Assembly.Load(library.Name).GetExportedTypes())
            .SelectMany(page => page.GetCustomAttributes<RouteAttribute>(inherit: false))
            .Select(route => route.Template)
            .Order().ToArray();

        Assert.NotEmpty(templates);
        Assert.Equal(templates, routes);
        Assert.Distinct(templates, StringComparer.OrdinalIgnoreCase);
        foreach (var template in templates)
        {
            Assert.Matches(@"^/[a-z][a-z0-9-]*(?:/(?:[a-z][a-z0-9-]*|\{[A-Za-z][A-Za-z0-9]*\}))*$", template);
            Assert.DoesNotMatch(@"(?:/|-)(?:dashboard|monitor|manage)(?:/|$)", template);
            Assert.DoesNotMatch(@"^/(ui|health|alive)(?:/|$)", template);
            Assert.DoesNotContain(template, new[] { "/channels", "/ai/providers" });
        }
    }
}
