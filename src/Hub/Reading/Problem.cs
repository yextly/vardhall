namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Something that is missing or old on a page.</summary>
/// <param name="Text">What it means for the reader, who knows neither the plugins nor their sources.</param>
/// <param name="Detail">The cause, for whoever can do something about it. Null when there is nothing to add.</param>
internal sealed record Problem(string Text, string? Detail = null);
