namespace Yextly.Vardhall.Collector.Connection;

/// <summary>Until when a build, or the report that something runs somewhere, counts.</summary>
/// <param name="Until">Null when it stays without a new report.</param>
/// <param name="IsOver">Whether that time is over.</param>
/// <param name="RenewedAt">When it was reported, uploaded or renewed last. Null when nobody did.</param>
/// <param name="RenewedBy">By which key.</param>
internal sealed record ItemTime(DateTimeOffset? Until, bool IsOver, DateTimeOffset? RenewedAt, string? RenewedBy);
