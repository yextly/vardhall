namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Another search did not finish in time, so this one did not start. The message is for the reader of a page.</summary>
internal sealed class SearchBusyException() : Exception("Another search is still running. Try again in a moment.");
