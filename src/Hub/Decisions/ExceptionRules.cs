using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>What an exception counts for, and until when.</summary>
internal static class ExceptionRules
{
    /// <summary>Without a review in time it ends, also when it is still needed.</summary>
    public static DateOnly GetLastDay(SupportException exception) => exception.RequiredUntil < exception.ReviewOn ? exception.RequiredUntil : exception.ReviewOn;

    public static ExceptionState GetState(SupportException exception, DateOnly today) =>
        exception.ReplacedBy != null ? ExceptionState.Reviewed
        : exception.EndedAt != null ? ExceptionState.Withdrawn
        : GetLastDay(exception) < today ? ExceptionState.Ended
        : ExceptionState.Active;

    public static bool Includes(SupportException exception, string environment) => exception.IsEverywhere || exception.Environments.Contains(environment, StringComparer.OrdinalIgnoreCase);
}
