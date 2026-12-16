using Microsoft.AspNetCore.Components;

namespace Verdict.Desktop;

/// <summary>A page that shows <see cref="VerdictApp"/> state and renders again after every change (polls, sends,
/// delivery states).</summary>
public abstract class LiveComponent : ComponentBase, IDisposable
{
    [Inject]
    internal VerdictApp App { get; set; } = null!;

    /// <summary>The texts of the app's current language (docs/desktop.md, "Language"); read on every render, so a
    /// language change shows at once.</summary>
    internal Texts Texts => App.Texts;

    public void Dispose()
    {
        App.Changed -= OnChanged;
        OnDisposing();
        GC.SuppressFinalize(this);
    }

    protected override void OnInitialized()
    {
        App.Changed += OnChanged;
    }

    protected override void OnParametersSet()
    {
        Refresh();
    }

    /// <summary>Drops what the page subscribed to besides <see cref="VerdictApp.Changed"/>.</summary>
    protected virtual void OnDisposing()
    {
    }

    /// <summary>Renders the page again after <see cref="Refresh"/>, on the renderer's thread (for other events than
    /// <see cref="VerdictApp.Changed"/>).</summary>
    protected void RefreshLater()
    {
        OnChanged();
    }

    /// <summary>Reads the state the page shows; runs on start, on new parameters and after every change.</summary>
    protected virtual void Refresh()
    {
    }

    private void OnChanged()
    {
        _ = InvokeAsync(() =>
        {
            Refresh();
            StateHasChanged();
        });
    }
}
