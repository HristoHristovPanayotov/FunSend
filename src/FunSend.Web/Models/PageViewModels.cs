using System.ComponentModel.DataAnnotations;
using FunSend.Data.Entities;
using FunSend.Data.Enums;
using FunSend.Services.Notifications;
using FunSend.Services.Reports;
using FunSend.Services.Social;
using FunSend.Services.Statistics;
using FunSend.Services.Videos;

namespace FunSend.Web.Models;

/// <summary>A profile: the header, then the videos of that author.</summary>
public class ProfileViewModel
{
    public required ProfileSummary Profile { get; init; }

    public PagedResult<VideoListItem> Videos { get; init; } =
        PagedResult<VideoListItem>.Empty(new PageRequest());

    public bool ViewerIsSignedIn { get; init; }

    public bool ViewerIsAdmin { get; init; }

    /// <summary>
    /// The author's own figures, loaded only for the owner of the profile and
    /// for an administrator; the service refuses anybody else.
    /// </summary>
    public CreatorActivity? Statistics { get; init; }
}

/// <summary>The notification list.</summary>
public class NotificationsViewModel
{
    public PagedResult<NotificationItem> Notifications { get; init; } =
        PagedResult<NotificationItem>.Empty(new PageRequest());

    public int UnreadCount { get; init; }

    public bool UnreadOnly { get; init; }
}

/// <summary>Everything on the administrator dashboard.</summary>
public class AdminDashboardViewModel
{
    public required PlatformStatistics Statistics { get; init; }

    public PagedResult<VideoViewCount> MostWatched { get; init; } =
        PagedResult<VideoViewCount>.Empty(new PageRequest());

    public PagedResult<CreatorActivity> MostActiveCreators { get; init; } =
        PagedResult<CreatorActivity>.Empty(new PageRequest());

    public IReadOnlyList<DailyViewCount> ViewsPerDay { get; init; } = [];

    /// <summary>The largest daily figure, so the bars can be scaled.</summary>
    public int PeakDailyViews => ViewsPerDay.Count == 0 ? 0 : ViewsPerDay.Max(d => d.Views);
}

/// <summary>What a viewer says when reporting a video or a comment.</summary>
public class ReportFormViewModel
{
    /// <summary>Set when reporting a video; otherwise CommentId is.</summary>
    public int? VideoId { get; set; }

    public int? CommentId { get; set; }

    /// <summary>Where to send the viewer back to.</summary>
    public int ReturnVideoId { get; set; }

    [Required(ErrorMessage = "Say what is wrong with it.")]
    [StringLength(Report.ReasonMaxLength, MinimumLength = 3,
        ErrorMessage = "The reason must be between {2} and {1} characters.")]
    [Display(Name = "What is wrong with it")]
    public string Reason { get; set; } = string.Empty;
}

/// <summary>The moderation queue.</summary>
public class ReportQueueViewModel
{
    public PagedResult<ReportItem> Reports { get; init; } =
        PagedResult<ReportItem>.Empty(new PageRequest());

    public required ReportCounts Counts { get; init; }

    /// <summary>Null means every state.</summary>
    public ReportStatus? Status { get; init; }
}

/// <summary>The reason a moderator gives when taking a video down.</summary>
public class ModerationViewModel
{
    public int VideoId { get; set; }

    [Required(ErrorMessage = "Give a reason.")]
    [StringLength(200, MinimumLength = 3,
        ErrorMessage = "The reason must be between {2} and {1} characters.")]
    [Display(Name = "Reason")]
    public string Reason { get; set; } = string.Empty;
}
