namespace Dokument.Domain.Audit;

/// <summary>
/// How long the audit log is kept (docs/design.md §18). Months are removed whole, so a month stays until all of it is
/// past the limit. Null keeps everything.
/// </summary>
public sealed record AuditSettings(int? KeepMonths)
{
    public static readonly AuditSettings Default = new(12);

    /// <summary>The choices on the page; null is "Forever".</summary>
    public static readonly IReadOnlyList<int?> Choices = [3, 6, 12, 24, 60, null];
}
