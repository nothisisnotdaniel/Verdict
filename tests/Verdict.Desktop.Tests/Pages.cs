using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Verdict.Desktop.Tests;

/// <summary>bUnit contexts, one per instance (each page injects its own <see cref="VerdictApp"/>).</summary>
internal sealed class Pages : IDisposable
{
    private readonly List<BunitContext> contexts = [];

    public BunitContext For(VerdictApp app)
    {
        BunitContext context = new();
        context.Services.AddSingleton(app);
        context.JSInterop.Mode = JSRuntimeMode.Strict;
        // App applies the theme on its first render and after each theme change (job 728, docs/themes.md).
        context.JSInterop.SetupVoid(ThemeScript.Function, _ => true).SetVoidResult();
        contexts.Add(context);
        return context;
    }

    public IRenderedComponent<T> Render<T>(VerdictApp app, Action<ComponentParameterCollectionBuilder<T>>? build = null)
        where T : IComponent
    {
        return For(app).Render(build ?? (_ => { }));
    }

    public void Dispose()
    {
        foreach (BunitContext context in contexts)
        {
            context.Dispose();
        }
    }
}
