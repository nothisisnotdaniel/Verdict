using Microsoft.AspNetCore.Components;

namespace Verdict.Desktop;

/// <summary>A page that shows <see cref="VerdictApp"/> state and renders again after every change (polls, sends,
/// delivery states).</summary>
public abstract class LiveComponent : ComponentBase, IDisposable
{
    [Inject]
    internal VerdictApp App { get; set; } = null!;

    public void Dispose()
    {
        App.Changed -= OnChanged;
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
