using FunSend.Data.Constants;
using FunSend.Data.Entities;
using FunSend.Services.Common;
using FunSend.Services.Profiles;
using FunSend.Services.Social;
using FunSend.Services.Statistics;
using FunSend.Services.Videos;
using FunSend.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace FunSend.Web.Controllers;

/// <summary>
/// An author page with the profile header, their videos and the follow button,
/// plus the form on which a user edits their own profile.
/// </summary>
public class ProfileController : Controller
{
    private readonly ISocialService _social;
    private readonly IVideoService _videos;
    private readonly IProfileService _profiles;
    private readonly IStatisticsService _statistics;
    private readonly UserManager<ApplicationUser> _users;
    private readonly AvatarUploadLimits _avatarLimits;

    public ProfileController(
        ISocialService social,
        IVideoService videos,
        IProfileService profiles,
        IStatisticsService statistics,
        UserManager<ApplicationUser> users,
        IOptions<AvatarUploadLimits> avatarLimits)
    {
        _social = social;
        _videos = videos;
        _profiles = profiles;
        _statistics = statistics;
        _users = users;
        _avatarLimits = avatarLimits.Value;
    }

    public async Task<IActionResult> Index(
        string id,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return NotFound();
        }

        var viewerId = _users.GetUserId(User);
        var isAdmin = User.IsInRole(RoleNames.Admin);

        var profile = await _social.GetProfileAsync(id, viewerId, cancellationToken);

        if (!profile.Succeeded || profile.Value is null)
        {
            return NotFound();
        }

        var videos = await _videos.GetByAuthorAsync(
            id,
            viewerId,
            new PageRequest(page),
            isAdmin,
            cancellationToken);

        // Only the owner of the profile and an administrator get the figures;
        // for anybody else the service answers Forbidden and the panel is left
        // off the page.
        CreatorActivity? statistics = null;

        if (viewerId is not null && (profile.Value.IsOwnProfile || isAdmin))
        {
            var activity = await _statistics.GetCreatorStatisticsAsync(
                id,
                viewerId,
                isAdmin,
                cancellationToken);

            statistics = activity.Value;
        }

        return View(new ProfileViewModel
        {
            Profile = profile.Value,
            Videos = videos,
            ViewerIsSignedIn = viewerId is not null,
            ViewerIsAdmin = isAdmin,
            Statistics = statistics
        });
    }

    /// <summary>
    /// The edit form. There is no id parameter on purpose: a user edits the
    /// profile they are signed in as, and nothing else.
    /// </summary>
    [Authorize]
    public async Task<IActionResult> Edit(CancellationToken cancellationToken = default)
    {
        var result = await _profiles.GetForEditAsync(_users.GetUserId(User)!, cancellationToken);

        if (!result.Succeeded || result.Value is null)
        {
            return NotFound();
        }

        return View(Describe(new ProfileEditViewModel
        {
            DisplayName = result.Value.DisplayName,
            Bio = result.Value.Bio,
            CurrentAvatarFileName = result.Value.AvatarFileName
        }));
    }

    [HttpPost]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Writes)]
    public async Task<IActionResult> Edit(
        ProfileEditViewModel model,
        CancellationToken cancellationToken = default)
    {
        var userId = _users.GetUserId(User)!;

        if (!ModelState.IsValid)
        {
            return View(await DescribeAsync(model, userId, cancellationToken));
        }

        AvatarUpload? avatar = null;
        Stream? avatarContent = null;

        try
        {
            if (model.Avatar is not null)
            {
                avatarContent = model.Avatar.OpenReadStream();

                avatar = new AvatarUpload(
                    model.Avatar.FileName,
                    model.Avatar.ContentType,
                    model.Avatar.Length,
                    avatarContent);
            }

            var result = await _profiles.UpdateAsync(new ProfileUpdateRequest
            {
                UserId = userId,
                DisplayName = model.DisplayName,
                Bio = model.Bio,
                Avatar = avatar,
                RemoveAvatar = model.RemoveAvatar
            }, cancellationToken);

            if (!result.Succeeded)
            {
                if (result.ErrorKind == ServiceErrorKind.Forbidden)
                {
                    return Forbid();
                }

                foreach (var error in result.Errors)
                {
                    ModelState.AddModelError(string.Empty, error);
                }

                return View(await DescribeAsync(model, userId, cancellationToken));
            }
        }
        finally
        {
            if (avatarContent is not null)
            {
                await avatarContent.DisposeAsync();
            }
        }

        TempData["Success"] = "Your profile was saved.";
        return RedirectToAction(nameof(Index), new { id = userId });
    }

    [HttpPost]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Writes)]
    public async Task<IActionResult> Follow(string id, CancellationToken cancellationToken = default)
    {
        var result = await _social.ToggleFollowAsync(
            _users.GetUserId(User)!,
            id,
            cancellationToken);

        if (!result.Succeeded)
        {
            if (result.ErrorKind == ServiceErrorKind.NotFound)
            {
                return NotFound();
            }

            TempData["Error"] = result.FirstError;
        }
        else
        {
            TempData["Success"] = result.Value!.ViewerFollows
                ? "You are now following this author."
                : "You stopped following this author.";
        }

        return RedirectToAction(nameof(Index), new { id });
    }

    /// <summary>Adds the configured limits, which the form shows as hints.</summary>
    private ProfileEditViewModel Describe(ProfileEditViewModel model)
    {
        model.MaxAvatarMegabytes = _avatarLimits.MaxFileSizeMegabytes;
        model.AllowedAvatarExtensions = string.Join(", ", _avatarLimits.AllowedExtensions);

        return model;
    }

    /// <summary>
    /// The same, plus the stored picture. The form does not post the current
    /// file name, so redisplaying the page after a validation error would
    /// otherwise lose the picture and the checkbox that removes it.
    /// </summary>
    private async Task<ProfileEditViewModel> DescribeAsync(
        ProfileEditViewModel model,
        string userId,
        CancellationToken cancellationToken)
    {
        var stored = await _profiles.GetForEditAsync(userId, cancellationToken);
        model.CurrentAvatarFileName = stored.Value?.AvatarFileName;

        return Describe(model);
    }
}
