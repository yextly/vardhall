using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>The plugin that knows the builds, and where it is.</summary>
internal sealed record InventorySource
{
    public required PluginContainer Container { get; init; }

    public required V1.PluginDescription Plugin { get; init; }
}
