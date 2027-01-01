using System.Reflection;

namespace Architecture.Tests;

/// <summary>
/// Guards the Onion and module boundaries using the references compiled into
/// each assembly (only references that the code actually uses appear there).
/// </summary>
public class DependencyRulesTests
{
    private static readonly string[] Modules =
        ["Identity", "CapsuleManagement", "ContentStorage", "DeliveryNotifications"];

    private const string Api = "DigitalTimeCapsule.Api";

    public static TheoryData<string> ModuleNames => new(Modules);

    private static string[] ReferencesOf(string assemblyName) =>
        Assembly.Load(assemblyName).GetReferencedAssemblies().Select(a => a.Name!).ToArray();

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Domain_DependsOnNoOuterLayer_AndNoFramework(string module)
    {
        var references = ReferencesOf($"{module}.Domain");

        Assert.DoesNotContain(references, r =>
            r.EndsWith(".Application") || r.EndsWith(".Infrastructure") || r == Api ||
            r.StartsWith("Microsoft.AspNetCore") || r.StartsWith("Microsoft.EntityFrameworkCore"));
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Application_DoesNotDependOnInfrastructureOrApi(string module)
    {
        var references = ReferencesOf($"{module}.Application");

        Assert.DoesNotContain(references, r => r.EndsWith(".Infrastructure") || r == Api);
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Module_DoesNotReferenceAnotherModule(string module)
    {
        var otherModules = Modules.Where(m => m != module).ToArray();

        foreach (var layer in new[] { "Domain", "Application", "Infrastructure" })
        {
            var references = ReferencesOf($"{module}.{layer}");
            Assert.DoesNotContain(references, r => otherModules.Any(o => r.StartsWith(o + ".")));
        }
    }
}
