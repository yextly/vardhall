using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace Yextly.Vardhall.Hub;

/// <summary>Refuses every address that another computer can reach, wherever it was set.</summary>
/// <remarks>It is checked where the server opens the address, because there are many ways to set one: options, variables and files.</remarks>
internal sealed class LoopbackListenerFactory(SocketTransportFactory factory) : IConnectionListenerFactory
{
    public ValueTask<IConnectionListener> BindAsync(EndPoint endpoint, CancellationToken cancellationToken = default) =>
        (endpoint is UnixDomainSocketEndPoint) || (endpoint is IPEndPoint address && IPAddress.IsLoopback(address.Address))
            ? factory.BindAsync(endpoint, cancellationToken)
            : throw new WebHostException($"The pages were started without a sign-in or without its second factor, so they are served on this computer only and not on {endpoint}.");
}
