using FunSend.Data.Constants;
using FunSend.Data.Entities;
using FunSend.Data.Enums;
using FunSend.Services.Common;
using FunSend.Services.Reports;
using FunSend.Services.Statistics;
using FunSend.Services.Videos;
using FunSend.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace FunSend.Web.Controllers;

/// <summary>
/// The administrator dashboard: the statistics and the two moderation actions
/// that phase one covers. The role check sits on the controller, so no action
/// can be reached without it.
/// </summary>
[Authorize(Roles = RoleNames.Admin)]
public class AdminController : Controller
{
    /// <summary>Reports shown on one page of the queue.</summary>
    public const int ReportsPerPage = 20;

    /// <summary>Rows shown in one page of a statistics table.</summary>
    public const int StatisticsPerPage = 10;

    private readonly IStatisticsService _statistics;
    private readonly IVideoService _videos;
    private readonly IReportService _reports;
    private readonly UserManager<ApplicationUser> _users;

    public AdminController(
        IStatisticsService statistics,
        IVideoService videos,
        IReportService reports,
        UserManager<ApplicationUser> users)
    {
        _statistics = statistics;
        _videos = videos;
        _reports = reports;
        _users = users;
    }

    /// <summary>
    /// The dashboard. The two tables page independently, so each carries its
    /// own page number in the address.
    /// </summary>
    public async Task<IActionResult> Index(
        int watchedPage = 1,
        int creatorsPage = 1,
        CancellationToken cancellationToken = default)
        => View(new AdminDashboardViewModel
        {
            Statistics = await _statistics.GetPlatformStatisticsAsync(cancellationToken),
            MostWatched = await _statistics.GetMostWatchedAsync(
                new PageRequest(watchedPage, StatisticsPerPage),
                cancellationToken),
            MostActiveCreators = await _statistics.GetMostActiveCreatorsAsync(
                new PageRequest(creatorsPage, StatisticsPerPage),
                cancellationToken),
            ViewsPerDay = await _statistics.GetViewsPerDayAsync(14, cancellationToken)
        });

    /// <summary>
    /// The moderation queue. Pending first by default, since that is the only
    /// state with anything to do; the other two are the record of what was
    /// decided.
    /// </summary>
    public async Task<IActionResult> Reports(
        ReportStatus? status = ReportStatus.Pending,
        int page = 1,
        CancellationToken cancellationToken = default)
        => View(new ReportQueueViewModel
        {
            Reports = await _reports.GetQueueAsync(
                status,
                new PageRequest(page, ReportsPerPage),
                cancellationToken),
            Counts = await _reports.GetCountsAsync(cancellationToken),
            Status = status
        });

    [HttpPost]
    public async Task<IActionResult> AcceptReport(
        int id,
        ReportStatus? status,
        CancellationToken cancellationToken = default)
    {
        var result = await _reports.AcceptAsync(id, _users.GetUserId(User)!, cancellationToken);

        if (result.ErrorKind == ServiceErrorKind.NotFound)
        {
            return NotFound();
        }

        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "The report was accepted and the content taken down."
            : result.FirstError;

        return RedirectToAction(nameof(Reports), new { status });
    }

    [HttpPost]
    public async Task<IActionResult> RejectReport(
        int id,
        ReportStatus? status,
        CancellationToken cancellationToken = default)
    {
        var result = await _reports.RejectAsync(id, _users.GetUserId(User)!, cancellationToken);

        if (result.ErrorKind == ServiceErrorKind.NotFound)
        {
            return NotFound();
        }

        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "The report was rejected and the content left as it is."
            : result.FirstError;

        return RedirectToAction(nameof(Reports), new { status });
    }

    /// <summary>Takes a video down without deleting it, and tells its author why.</summary>
    [HttpPost]
    public async Task<IActionResult> RemoveVideo(
        ModerationViewModel model,
        CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Give a reason for taking the video down.";
            return RedirectToAction("Details", "Videos", new { id = model.VideoId });
        }

        var result = await _videos.RemoveByModeratorAsync(
            model.VideoId,
            _users.GetUserId(User)!,
            model.Reason,
            cancellationToken);

        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "The video was taken down and its author was notified."
            : result.FirstError;

        return RedirectToAction("Details", "Videos", new { id = model.VideoId });
    }

    /// <summary>
    /// Blocks or unblocks a user. Blocking also locks the account out and
    /// renews the security stamp, which ends the session that user already has.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> ToggleBlock(string id, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(id);

        if (user is null)
        {
            return NotFound();
        }

        if (user.Id == _users.GetUserId(User))
        {
            TempData["Error"] = "You cannot block your own account.";
            return RedirectToAction("Index", "Profile", new { id });
        }

        user.IsBlocked = !user.IsBlocked;

        await _users.SetLockoutEndDateAsync(
            user,
            user.IsBlocked ? DateTimeOffset.MaxValue : null);

        await _users.UpdateAsync(user);
        await _users.UpdateSecurityStampAsync(user);

        TempData["Success"] = user.IsBlocked
            ? "The user is blocked and signed out."
            : "The user is unblocked.";

        return RedirectToAction("Index", "Profile", new { id });
    }
}
