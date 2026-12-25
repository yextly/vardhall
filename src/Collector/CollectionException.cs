namespace Yextly.Vardhall.Collector;

/// <summary>The input cannot give a complete SBOM. The message is shown to the user as it is.</summary>
internal sealed class CollectionException : Exception
{
    public CollectionException(string message)
        : base(message)
    {
    }

    public CollectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
