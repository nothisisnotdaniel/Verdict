using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Verdict.Core.Tests;

/// <summary>Job 888 AC-7: every <see cref="WindowsFactAttribute"/> test carries the trait <c>Category=Windows</c>,
/// which the Windows job of ci.yml filters on. Runs on every OS: xUnit's own test case reads the traits.</summary>
public sealed class WindowsFactTests
{
    [Fact]
    public void AttributeIsATraitAttributeWithTheWindowsDiscoverer()
    {
        Assert.True(typeof(ITraitAttribute).IsAssignableFrom(typeof(WindowsFactAttribute)));
        Assert.Single(typeof(WindowsFactAttribute).GetCustomAttributes<TraitDiscovererAttribute>());
        Assert.Equal(WindowsTraitDiscoverer.TypeName, typeof(WindowsTraitDiscoverer).FullName);
        Assert.Equal(WindowsTraitDiscoverer.AssemblyName, typeof(WindowsTraitDiscoverer).Assembly.GetName().Name);

        KeyValuePair<string, string> trait = Assert.Single(new WindowsTraitDiscoverer().GetTraits(null!));
        Assert.Equal(new KeyValuePair<string, string>("Category", "Windows"), trait);
    }

    [Fact]
    public void EveryWindowsFactTestHasTheCategoryWindowsTrait()
    {
        MethodInfo[] methods = typeof(WindowsFactTests).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(method => method.GetCustomAttribute<WindowsFactAttribute>() is not null)
            .ToArray();

        Assert.NotEmpty(methods);
        foreach (MethodInfo method in methods)
        {
            Dictionary<string, List<string>> traits = TraitsOf(method);
            Assert.True(traits.ContainsKey("Category"), method.Name);
            Assert.Equal(["Windows"], traits["Category"]);
        }
    }

    [Fact]
    public void PlainFactHasNoCategoryTrait()
    {
        MethodInfo method = typeof(WindowsFactTests).GetMethod(nameof(PlainFactHasNoCategoryTrait))!;

        Assert.False(TraitsOf(method).ContainsKey("Category"));
    }

    private static Dictionary<string, List<string>> TraitsOf(MethodInfo method)
    {
        ITypeInfo type = Reflector.Wrap(method.DeclaringType!);
        TestAssembly assembly = new(Reflector.Wrap(method.DeclaringType!.Assembly));
        TestCollection collection = new(assembly, type, "traits");
        TestMethod testMethod = new(new TestClass(collection, type), Reflector.Wrap(method));
        using XunitTestCase testCase = new(
            new NullMessageSink(), TestMethodDisplay.ClassAndMethod, TestMethodDisplayOptions.None, testMethod);
        return testCase.Traits;
    }
}
