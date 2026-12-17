using FunSend.Data.Entities;
using FunSend.Services.Common;
using FunSend.Services.Reports;
using FunSend.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FunSend.Web.Controllers;

/// <summary>
/// Reporting a video or a comment. The queue a moderator works through is on
/// the administrator controller, where the role check already is.
/// </summary>
[Authorize]
[EnableRateLimiting(RateLimitPolicies.Writes)]
public class ReportsController : Controller
{
    private readonly IReportService _reports;
    private readonly UserManager<ApplicationUser> _users;

    public ReportsController(IReportService reports, UserManager<ApplicationUser> users)
    {
        _reports = reports;
        _users = users;
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        ReportFormViewModel model,
        CancellationToken cancellationToken = default)
    {
        if (model.VideoId is null && model.CommentId is null)
        {
            return BadRequest("A report has to be about a video or a comment.");
        }

        if (model.VideoId is not null && model.CommentId is not null)
        {
            return BadRequest("A report is about a video or a comment, never both.");
        }

        if (!ModelState.IsValid)
        {
            TempData["Error"] = ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .FirstOrDefault() ?? "The report could not be saved.";

            return Back(model);
        }

        var reporterId = _users.GetUserId(User)!;

        var result = model.VideoId is int videoId
            ? await _reports.ReportVideoAsync(videoId, reporterId, model.Reason, cancellationToken)
            : await _reports.ReportCommentAsync(
                model.CommentId!.Value, reporterId, model.Reason, cancellationToken);

        if (result.Succeeded)
        {
            TempData["Success"] = "Thank you. A moderator will look at it.";
            return Back(model);
        }

        switch (result.ErrorKind)
        {
            case ServiceErrorKind.NotFound:
                return NotFound();

            case ServiceErrorKind.Forbidden:
                return Forbid();

            default:
                TempData["Error"] = result.FirstError;
                return Back(model);
        }
    }

    /// <summary>
    /// Back to the video the report was filed from. A comment report carries
    /// the video it sits under, so both kinds land in the same place.
    /// </summary>
    private RedirectToActionResult Back(ReportFormViewModel model)
    {
        var videoId = model.ReturnVideoId > 0 ? model.ReturnVideoId : model.VideoId;

        return videoId is int id
            ? RedirectToAction("Details", "Videos", new { id })
            : RedirectToAction("Index", "Home");
    }
}
