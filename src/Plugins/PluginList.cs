using Grpc.Core;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins;

/// <summary>The plugins in this container.</summary>
public sealed class PluginList(IReadOnlyList<PluginDescription> plugins)
{
    public IReadOnlyList<PluginDescription> All => plugins;

    /// <summary>Refuses a request for a plugin that is not here, or that does something else.</summary>
    public void Require(string id, PluginKind kind)
    {
        if (!plugins.Any(x => (x.Id == id) && x.Kinds.Contains(kind)))
        {
            throw new RpcException(new Status(StatusCode.NotFound, "There is no such plugin here."));
        }
    }
}
