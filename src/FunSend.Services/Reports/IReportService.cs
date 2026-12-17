using FunSend.Data.Enums;
using FunSend.Services.Common;
using FunSend.Services.Videos;

namespace FunSend.Services.Reports;

/// <summary>One row of the moderation queue.</summary>
public sealed record ReportItem
{
    public int Id { get; init; }
    public string Reason { get; init; } = string.Empty;
    public ReportStatus Status { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ResolvedAt { get; init; }

    public string ReporterId { get; init; } = string.Empty;
    public string ReporterDisplayName { get; init; } = string.Empty;

    /// <summary>The moderator who decided it; null while it is still waiting.</summary>
    public string? ResolvedById { get; init; }
    public string? ResolvedByDisplayName { get; init; }

    /// <summary>Set when the report is about a video.</summary>
    public int? VideoId { get; init; }
    public string? VideoTitle { get; init; }

    /// <summary>Set when the report is about a comment.</summary>
    public int? CommentId { get; init; }
    public string? CommentText { get; init; }
    public int? CommentVideoId { get; init; }

    /// <summary>Whoever wrote the thing being reported.</summary>
    public string TargetAuthorId { get; init; } = string.Empty;
    public string TargetAuthorDisplayName { get; init; } = string.Empty;

    /// <summary>True when the video or comment has already been taken down.</summary>
    public bool TargetAlreadyRemoved { get; init; }

    public bool IsAboutVideo => VideoId is not null;
}

/// <summary>How many reports are waiting, per state, for the queue's tabs.</summary>
public sealed record ReportCounts(int Pending, int Accepted, int Rejected);

/// <summary>
/// Abuse reports and the queue a moderator works through.
///
/// Anyone signed in may report a video or a comment they can see, but not
/// their own and not the same thing twice while a report on it is still open.
/// Resolving one is an administrator's job: accepting it takes the content
/// down and tells its author, rejecting it leaves the content alone. Either
/// way the report keeps its row, so the queue is also the record of what was
/// decided.
/// </summary>
public interface IReportService
{
    Task<ServiceResult<int>> ReportVideoAsync(
        int videoId,
        string reporterId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<int>> ReportCommentAsync(
        int commentId,
        string reporterId,
        string reason,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The queue, newest first, narrowed to one state when asked. For
    /// administrators; the controller carries the role check.
    /// </summary>
    Task<PagedResult<ReportItem>> GetQueueAsync(
        ReportStatus? status,
        PageRequest page,
        CancellationToken cancellationToken = default);

    Task<ReportCounts> GetCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Accepts a report: the video is taken down or the comment removed, and
    /// its author is told. Every other open report on the same thing is
    /// resolved with it, so the queue does not ask twice about one decision.
    /// </summary>
    Task<ServiceResult> AcceptAsync(
        int reportId,
        string moderatorId,
        CancellationToken cancellationToken = default);

    /// <summary>Rejects a report and leaves the content as it is.</summary>
    Task<ServiceResult> RejectAsync(
        int reportId,
        string moderatorId,
        CancellationToken cancellationToken = default);
}
