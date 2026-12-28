namespace Yextly.Vardhall.Web.Client;

/// <summary>Where a page belongs in the menu, when only its content says it. A build can be an application, a container or a bundle.</summary>
public sealed class PagePlace
{
    /// <summary>The address of the entry in the menu. Null when it is not known yet.</summary>
    public string? Menu { get; private set; }

    public event Action? Changed;

    public void Set(string? menu)
    {
        if (Menu != menu)
        {
            Menu = menu;
            Changed?.Invoke();
        }
    }
}
