namespace Yextly.Vardhall.Web.Client.Contracts;

public enum PluginFailureKind
{
    Unknown,
    NameNotFound,
    NoConnection,
    NoSecureConnection,
    Proxy,
    Timeout,
    HttpStatus,
    UnusableAnswer,

    /// <summary>The plugin reads another program, and that one could not load the source.</summary>
    NotLoaded,
}
