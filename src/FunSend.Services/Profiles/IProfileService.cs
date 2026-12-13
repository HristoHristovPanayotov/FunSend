using FunSend.Services.Common;

namespace FunSend.Services.Profiles;

/// <summary>The current profile values, for filling the edit form.</summary>
public sealed record ProfileEditData
{
    public string UserId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? Bio { get; init; }
    public string? AvatarFileName { get; init; }
}

/// <summary>A profile picture on its way in, without any ASP.NET types.</summary>
/// <param name="FileName">Original name, used only for its extension.</param>
/// <param name="ContentType">Content type the browser sent, when there is one.</param>
/// <param name="SizeBytes">Size of the uploaded picture.</param>
/// <param name="Content">The picture itself, positioned at the start.</param>
public sealed record AvatarUpload(
    string FileName,
    string? ContentType,
    long SizeBytes,
    Stream Content);

/// <summary>What the user asks to change about their profile.</summary>
public sealed record ProfileUpdateRequest
{
    public required string UserId { get; init; }
    public required string DisplayName { get; init; }
    public string? Bio { get; init; }

    /// <summary>A new picture, or null to keep the current one.</summary>
    public AvatarUpload? Avatar { get; init; }

    /// <summary>True to remove the current picture without uploading another.</summary>
    public bool RemoveAvatar { get; init; }
}

/// <summary>Limits for a profile picture, kept in configuration like the video limits.</summary>
public class AvatarUploadLimits
{
    public const string SectionName = "AvatarUpload";

    public long MaxFileSizeBytes { get; set; } = 2L * 1024 * 1024;

    // Configuration adds to these defaults rather than replacing them, so
    // AddFunSendServices de-duplicates them after binding.
    public string[] AllowedExtensions { get; set; } = [".jpg", ".jpeg", ".png", ".webp"];

    public string[] AllowedContentTypes { get; set; } =
    [
        "image/jpeg",
        "image/png",
        "image/webp"
    ];

    public double MaxFileSizeMegabytes => MaxFileSizeBytes / 1024d / 1024d;
}

/// <summary>
/// Reading and changing a user's own profile. A user can only ever edit their
/// own, which is why every method takes the id and none of them trusts a id
/// coming from a form.
/// </summary>
public interface IProfileService
{
    Task<ServiceResult<ProfileEditData>> GetForEditAsync(
        string userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the display name and biography, and replaces or removes the
    /// picture when the request asks for it. The old picture is deleted only
    /// after the new row is saved.
    /// </summary>
    Task<ServiceResult> UpdateAsync(
        ProfileUpdateRequest request,
        CancellationToken cancellationToken = default);
}
