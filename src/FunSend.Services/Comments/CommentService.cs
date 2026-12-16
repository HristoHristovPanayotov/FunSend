using FunSend.Data;
using FunSend.Data.Entities;
using FunSend.Data.Enums;
using FunSend.Services.Common;
using FunSend.Services.Notifications;
using FunSend.Services.Videos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FunSend.Services.Comments;

/// <inheritdoc cref="ICommentService"/>
public class CommentService : ICommentService
{
    private readonly FunSendDbContext _db;
    private readonly INotificationService _notifications;
    private readonly ILogger<CommentService> _logger;

    public CommentService(
        FunSendDbContext db,
        INotificationService notifications,
        ILogger<CommentService> logger)
    {
        _db = db;
        _notifications = notifications;
        _logger = logger;
    }

    public async Task<ServiceResult<PagedResult<CommentItem>>> GetForVideoAsync(
        int videoId,
        string? viewerId,
        PageRequest page,
        bool isAdmin = false,
        CancellationToken cancellationToken = default)
    {
        var video = await _db.Videos
            .AsNoTracking()
            .Where(v => v.Id == videoId)
            .VisibleTo(_db, viewerId, isAdmin)
            .Select(v => new { v.UserId })
            .FirstOrDefaultAsync(cancellationToken);

        if (video is null)
        {
            return ServiceResult<PagedResult<CommentItem>>.NotFound(
                "The video does not exist or is not available to you.");
        }

        var query = _db.Comments
            .AsNoTracking()
            .Where(c => c.VideoId == videoId);

        // A comment that was taken down stays in the table for the record, but
        // only a moderator sees that it is there.
        if (!isAdmin)
        {
            query = query.Where(c => !c.IsRemoved);
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderBy(c => c.CreatedAt)
            .ThenBy(c => c.Id)
            .Skip(page.Skip)
            .Take(page.Take)
            .Select(c => new CommentItem
            {
                Id = c.Id,
                Text = c.Text,
                CreatedAt = c.CreatedAt,
                IsRemoved = c.IsRemoved,
                AuthorId = c.UserId,
                AuthorDisplayName = c.User!.DisplayName,
                AuthorAvatarFileName = c.User.AvatarFileName,
                ViewerCanRemove = isAdmin
                    || (viewerId != null && (c.UserId == viewerId || video.UserId == viewerId))
            })
            .ToListAsync(cancellationToken);

        return ServiceResult<PagedResult<CommentItem>>.Success(
            new PagedResult<CommentItem>(items, total, Math.Max(page.Page, 1), page.Take));
    }

    public async Task<ServiceResult<int>> AddAsync(
        int videoId,
        string userId,
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return ServiceResult<int>.Forbidden("Sign in to write a comment.");
        }

        var trimmed = text?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            return ServiceResult<int>.Invalid("A comment cannot be empty.");
        }

        if (trimmed.Length > Comment.TextMaxLength)
        {
            return ServiceResult<int>.Invalid(
                $"A comment cannot be longer than {Comment.TextMaxLength} characters.");
        }

        var author = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.DisplayName, u.IsBlocked })
            .FirstOrDefaultAsync(cancellationToken);

        if (author is null)
        {
            return ServiceResult<int>.NotFound("The user does not exist.");
        }

        if (author.IsBlocked)
        {
            return ServiceResult<int>.Forbidden("A blocked user cannot write comments.");
        }

        var video = await _db.Videos
            .AsNoTracking()
            .Where(v => v.Id == videoId)
            .VisibleTo(_db, userId)
            .Select(v => new { v.Id, v.Title, v.UserId, v.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (video is null)
        {
            return ServiceResult<int>.NotFound(
                "The video does not exist or is not available to you.");
        }

        if (video.Status == VideoStatus.Removed)
        {
            return ServiceResult<int>.Conflict("This video has been taken down.");
        }

        var comment = new Comment
        {
            Text = trimmed,
            VideoId = videoId,
            UserId = userId,
            CreatedAt = DateTime.UtcNow
        };

        _db.Comments.Add(comment);
        await _db.SaveChangesAsync(cancellationToken);

        await _notifications.NotifyAsync(
            video.UserId,
            NotificationType.VideoCommented,
            $"{author.DisplayName} commented on your video \"{video.Title}\".",
            userId,
            video.Id,
            cancellationToken);

        _logger.LogInformation(
            "User {UserId} commented on video {VideoId}.",
            userId,
            videoId);

        return ServiceResult<int>.Success(comment.Id);
    }

    public async Task<ServiceResult> RemoveAsync(
        int commentId,
        string userId,
        bool isAdmin = false,
        CancellationToken cancellationToken = default)
    {
        var comment = await _db.Comments
            .Include(c => c.Video)
            .FirstOrDefaultAsync(c => c.Id == commentId, cancellationToken);

        if (comment is null)
        {
            return ServiceResult.NotFound("The comment does not exist.");
        }

        var isCommentAuthor = comment.UserId == userId;
        var isVideoAuthor = comment.Video?.UserId == userId;

        if (!isAdmin && !isCommentAuthor && !isVideoAuthor)
        {
            return ServiceResult.Forbidden(
                "Only the person who wrote it, the author of the video or an administrator can remove this comment.");
        }

        if (comment.IsRemoved)
        {
            return ServiceResult.Success();
        }

        comment.IsRemoved = true;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Comment {CommentId} removed by {UserId} (administrator: {IsAdmin}).",
            commentId,
            userId,
            isAdmin);

        return ServiceResult.Success();
    }
}
