namespace Yextly.Vardhall.Collector.Environments;

/// <param name="Environment">Its name in small letters.</param>
/// <param name="Container">What runs there, without an SBOM in the hub.</param>
internal sealed record UncheckedContainer(string Environment, ContainerReference Container);
