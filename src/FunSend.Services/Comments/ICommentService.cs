using FunSend.Services.Common;
using FunSend.Services.Videos;

namespace FunSend.Services.Comments;

/// <summary>One comment as the video page shows it.</summary>
public sealed record CommentItem
{
    public int Id { get; init; }
    public string Text { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
    public bool IsRemoved { get; init; }
    public string AuthorId { get; init; } = string.Empty;
    public string AuthorDisplayName { get; init; } = string.Empty;
    public string? AuthorAvatarFileName { get; init; }

    /// <summary>True when the viewer may take this comment down.</summary>
    public bool ViewerCanRemove { get; init; }
}

/// <summary>
/// Comments under a video.
///
/// Who may take one down follows the same shape as deleting a video: the
/// person who wrote it, the author of the video it sits under, and an
/// administrator. Taking one down sets IsRemoved rather than deleting the row,
/// because the design says moderation keeps its history.
/// </summary>
public interface ICommentService
{
    /// <summary>
    /// The comments under a video, oldest first, as a conversation reads.
    /// NotFound when the video does not exist or the viewer may not see it.
    /// A comment that was taken down is shown only to an administrator.
    /// </summary>
    Task<ServiceResult<PagedResult<CommentItem>>> GetForVideoAsync(
        int videoId,
        string? viewerId,
        PageRequest page,
        bool isAdmin = false,
        CancellationToken cancellationToken = default);

    /// <summary>Writes a comment and tells the video's author about it.</summary>
    Task<ServiceResult<int>> AddAsync(
        int videoId,
        string userId,
        string text,
        CancellationToken cancellationToken = default);

    /// <summary>Takes a comment down, keeping the row.</summary>
    Task<ServiceResult> RemoveAsync(
        int commentId,
        string userId,
        bool isAdmin = false,
        CancellationToken cancellationToken = default);
}
