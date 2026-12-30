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
}
