using FunSend.Data;
using FunSend.Data.Entities;
using FunSend.Data.Enums;
using FunSend.Services.Comments;
using FunSend.Services.Common;
using FunSend.Services.Videos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FunSend.Services.Reports;

/// <summary>
/// <inheritdoc cref="IReportService"/>
///
/// Accepting a report reuses the two services that already know how to take
/// something down, rather than reaching for Status and IsRemoved here: the
/// notification to the author and the rule about keeping the row live in one
/// place each, and this service decides only which of them to call.
/// </summary>
public class ReportService : IReportService
{
    private readonly FunSendDbContext _db;
    private readonly IVideoService _videos;
    private readonly ICommentService _comments;
    private readonly ILogger<ReportService> _logger;

    public ReportService(
        FunSendDbContext db,
        IVideoService videos,
        ICommentService comments,
        ILogger<ReportService> logger)
    {
        _db = db;
        _videos = videos;
        _comments = comments;
        _logger = logger;
    }

    public async Task<ServiceResult<int>> ReportVideoAsync(
        int videoId,
        string reporterId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var checks = await CheckReporterAsync(reporterId, reason, cancellationToken);

        if (!checks.Succeeded)
        {
            return checks;
        }

        var video = await _db.Videos
            .AsNoTracking()
            .Where(v => v.Id == videoId)
            .VisibleTo(_db, reporterId)
            .Select(v => new { v.Id, v.UserId })
            .FirstOrDefaultAsync(cancellationToken);

        if (video is null)
        {
            return ServiceResult<int>.NotFound(
                "The video does not exist or is not available to you.");
        }

        if (video.UserId == reporterId)
        {
            return ServiceResult<int>.Invalid("You cannot report your own video.");
        }

        var alreadyOpen = await _db.Reports.AnyAsync(
            r => r.VideoId == videoId
                && r.ReporterId == reporterId
                && r.Status == ReportStatus.Pending,
            cancellationToken);

        if (alreadyOpen)
        {
            return ServiceResult<int>.Conflict(
                "You have already reported this video; a moderator is looking at it.");
        }

        return await SaveAsync(
            new Report
            {
                Reason = reason.Trim(),
                VideoId = videoId,
                ReporterId = reporterId,
                Status = ReportStatus.Pending,
                CreatedAt = DateTime.UtcNow
            },
            cancellationToken);
    }

    public async Task<ServiceResult<int>> ReportCommentAsync(
        int commentId,
        string reporterId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var checks = await CheckReporterAsync(reporterId, reason, cancellationToken);

        if (!checks.Succeeded)
        {
            return checks;
        }

        var comment = await _db.Comments
            .AsNoTracking()
            .Where(c => c.Id == commentId && !c.IsRemoved)
            .Select(c => new { c.Id, c.UserId, c.VideoId })
            .FirstOrDefaultAsync(cancellationToken);

        if (comment is null)
        {
            return ServiceResult<int>.NotFound("The comment does not exist.");
        }

        // The comment is only reportable if its video is: otherwise a stranger
        // could reach into a private video through one of its comments.
        var videoVisible = await _db.Videos
            .AsNoTracking()
            .Where(v => v.Id == comment.VideoId)
            .VisibleTo(_db, reporterId)
            .AnyAsync(cancellationToken);

        if (!videoVisible)
        {
            return ServiceResult<int>.NotFound("The comment does not exist.");
        }

        if (comment.UserId == reporterId)
        {
            return ServiceResult<int>.Invalid("You cannot report your own comment.");
        }

        var alreadyOpen = await _db.Reports.AnyAsync(
            r => r.CommentId == commentId
                && r.ReporterId == reporterId
                && r.Status == ReportStatus.Pending,
            cancellationToken);

        if (alreadyOpen)
        {
            return ServiceResult<int>.Conflict(
                "You have already reported this comment; a moderator is looking at it.");
        }

        return await SaveAsync(
            new Report
            {
                Reason = reason.Trim(),
                CommentId = commentId,
                ReporterId = reporterId,
                Status = ReportStatus.Pending,
                CreatedAt = DateTime.UtcNow
            },
            cancellationToken);
    }

    public async Task<PagedResult<ReportItem>> GetQueueAsync(
        ReportStatus? status,
        PageRequest page,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Reports.AsNoTracking();

        if (status is not null)
        {
            query = query.Where(r => r.Status == status);
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Skip(page.Skip)
            .Take(page.Take)
            .Select(r => new ReportItem
            {
                Id = r.Id,
                Reason = r.Reason,
                Status = r.Status,
                CreatedAt = r.CreatedAt,
                ResolvedAt = r.ResolvedAt,
                ReporterId = r.ReporterId,
                ReporterDisplayName = r.Reporter!.DisplayName,
                ResolvedById = r.ResolvedById,
                ResolvedByDisplayName = r.ResolvedBy != null ? r.ResolvedBy.DisplayName : null,
                VideoId = r.VideoId,
                VideoTitle = r.Video != null ? r.Video.Title : null,
                CommentId = r.CommentId,
                CommentText = r.Comment != null ? r.Comment.Text : null,
                CommentVideoId = r.Comment != null ? r.Comment.VideoId : null,
                TargetAuthorId = r.Video != null
                    ? r.Video.UserId
                    : r.Comment!.UserId,
                TargetAuthorDisplayName = r.Video != null
                    ? r.Video.User!.DisplayName
                    : r.Comment!.User!.DisplayName,
                TargetAlreadyRemoved = r.Video != null
                    ? r.Video.Status == VideoStatus.Removed
                    : r.Comment!.IsRemoved
            })
            .ToListAsync(cancellationToken);

        return new PagedResult<ReportItem>(items, total, Math.Max(page.Page, 1), page.Take);
    }

    public async Task<ReportCounts> GetCountsAsync(CancellationToken cancellationToken = default)
        => new(
            await _db.Reports.CountAsync(r => r.Status == ReportStatus.Pending, cancellationToken),
            await _db.Reports.CountAsync(r => r.Status == ReportStatus.Accepted, cancellationToken),
            await _db.Reports.CountAsync(r => r.Status == ReportStatus.Rejected, cancellationToken));

    public async Task<ServiceResult> AcceptAsync(
        int reportId,
        string moderatorId,
        CancellationToken cancellationToken = default)
    {
        var report = await _db.Reports
            .FirstOrDefaultAsync(r => r.Id == reportId, cancellationToken);

        if (report is null)
        {
            return ServiceResult.NotFound("The report does not exist.");
        }

        if (report.Status != ReportStatus.Pending)
        {
            return ServiceResult.Conflict("This report has already been dealt with.");
        }

        if (report.VideoId is int videoId)
        {
            var takedown = await _videos.RemoveByModeratorAsync(
                videoId,
                moderatorId,
                report.Reason,
                cancellationToken);

            // RemoveByModeratorAsync resolves every pending report on that
            // video, this one included, so there is nothing left to do here.
            // A video already down answers Conflict, and then only this report
            // still needs closing.
            if (takedown.Succeeded)
            {
                _logger.LogInformation(
                    "Moderator {ModeratorId} accepted report {ReportId} and took video {VideoId} down.",
                    moderatorId,
                    reportId,
                    videoId);

                return ServiceResult.Success();
            }

            if (takedown.ErrorKind != ServiceErrorKind.Conflict)
            {
                return takedown;
            }
        }
        else if (report.CommentId is int commentId)
        {
            var removal = await _comments.RemoveAsync(
                commentId,
                moderatorId,
                isAdmin: true,
                cancellationToken);

            if (!removal.Succeeded)
            {
                return removal;
            }
        }

        report.Status = ReportStatus.Accepted;
        report.ResolvedAt = DateTime.UtcNow;
        report.ResolvedById = moderatorId;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Moderator {ModeratorId} accepted report {ReportId}.",
            moderatorId,
            reportId);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult> RejectAsync(
        int reportId,
        string moderatorId,
        CancellationToken cancellationToken = default)
    {
        var report = await _db.Reports
            .FirstOrDefaultAsync(r => r.Id == reportId, cancellationToken);

        if (report is null)
        {
            return ServiceResult.NotFound("The report does not exist.");
        }

        if (report.Status != ReportStatus.Pending)
        {
            return ServiceResult.Conflict("This report has already been dealt with.");
        }

        report.Status = ReportStatus.Rejected;
        report.ResolvedAt = DateTime.UtcNow;
        report.ResolvedById = moderatorId;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Moderator {ModeratorId} rejected report {ReportId}.",
            moderatorId,
            reportId);

        return ServiceResult.Success();
    }

    /// <summary>The checks both kinds of report share.</summary>
    private async Task<ServiceResult<int>> CheckReporterAsync(
        string reporterId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(reporterId))
        {
            return ServiceResult<int>.Forbidden("Sign in to report something.");
        }

        var trimmed = reason?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            return ServiceResult<int>.Invalid("Say what is wrong with it.");
        }

        if (trimmed.Length > Report.ReasonMaxLength)
        {
            return ServiceResult<int>.Invalid(
                $"The reason cannot be longer than {Report.ReasonMaxLength} characters.");
        }

        var reporter = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == reporterId)
            .Select(u => new { u.IsBlocked })
            .FirstOrDefaultAsync(cancellationToken);

        if (reporter is null)
        {
            return ServiceResult<int>.NotFound("The user does not exist.");
        }

        return reporter.IsBlocked
            ? ServiceResult<int>.Forbidden("A blocked user cannot report anything.")
            : ServiceResult<int>.Success(0);
    }

    private async Task<ServiceResult<int>> SaveAsync(
        Report report,
        CancellationToken cancellationToken)
    {
        _db.Reports.Add(report);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "User {ReporterId} reported {Target} {TargetId}.",
            report.ReporterId,
            report.VideoId is not null ? "video" : "comment",
            report.VideoId ?? report.CommentId);

        return ServiceResult<int>.Success(report.Id);
    }
}
