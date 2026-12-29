using Microsoft.AspNetCore.Components;

namespace Yextly.Vardhall.Web.Client;

/// <summary>A part of a page with a text that names a limit. It is drawn again when the limits become known, or change.</summary>
public abstract class LimitsComponent : ComponentBase, IDisposable
{
    [Inject]
    protected LimitTexts Limits { get; set; } = null!;

    protected override void OnInitialized() => Limits.Changed += OnChanged;

    public virtual void Dispose()
    {
        Limits.Changed -= OnChanged;
        GC.SuppressFinalize(this);
    }

    private void OnChanged() => _ = InvokeAsync(StateHasChanged);
}
