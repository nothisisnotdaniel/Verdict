using Xunit.Abstractions;
using Xunit.Sdk;

namespace Verdict.Core.Tests;

/// <summary>
/// A fact that runs only on Windows: it checks behaviour of the Windows file API (links, junctions, long paths, the
/// unshared lock file). On macOS and Linux the test is reported as skipped. Every such test carries the trait
/// <c>Category=Windows</c>, so the Windows job of ci.yml runs exactly these with
/// <c>--filter "Category=Windows"</c>; the Windows leg of release.yml runs them with the rest of the suite.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
[TraitDiscoverer(WindowsTraitDiscoverer.TypeName, WindowsTraitDiscoverer.AssemblyName)]
public sealed class WindowsFactAttribute : FactAttribute, ITraitAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Checks the Windows file API, which exists only on Windows.";
        }
    }
}

/// <summary>Gives every <see cref="WindowsFactAttribute"/> test the trait <c>Category=Windows</c>. Public, because
/// xUnit creates it by name.</summary>
public sealed class WindowsTraitDiscoverer : ITraitDiscoverer
{
    public const string TypeName = "Verdict.Core.Tests.WindowsTraitDiscoverer";

    public const string AssemblyName = "Verdict.Core.Tests";

    public const string Category = "Category";

    public const string Windows = "Windows";

    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
    {
        return [new KeyValuePair<string, string>(Category, Windows)];
    }
}
