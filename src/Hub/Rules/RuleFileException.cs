namespace Yextly.Vardhall.Hub.Rules;

/// <summary>A file with rules cannot be used. The message says why, for whoever wrote it.</summary>
internal sealed class RuleFileException(string message, Exception? innerException = null) : Exception(message, innerException);
