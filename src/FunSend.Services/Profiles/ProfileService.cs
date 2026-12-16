using FunSend.Data;
using FunSend.Data.Entities;
using FunSend.Services.Common;
using FunSend.Services.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FunSend.Services.Profiles;

/// <inheritdoc cref="IProfileService"/>
public class ProfileService : IProfileService
{
    private readonly FunSendDbContext _db;
    private readonly IAvatarStorage _avatars;
    private readonly AvatarUploadLimits _limits;
    private readonly ILogger<ProfileService> _logger;

    public ProfileService(
        FunSendDbContext db,
        IAvatarStorage avatars,
        IOptions<AvatarUploadLimits> limits,
        ILogger<ProfileService> logger)
    {
        _db = db;
        _avatars = avatars;
        _limits = limits.Value;
        _logger = logger;
    }

    public async Task<ServiceResult<ProfileEditData>> GetForEditAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return ServiceResult<ProfileEditData>.Forbidden("Sign in to edit your profile.");
        }

        var data = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new ProfileEditData
            {
                UserId = u.Id,
                DisplayName = u.DisplayName,
                Bio = u.Bio,
                AvatarFileName = u.AvatarFileName
            })
            .FirstOrDefaultAsync(cancellationToken);

        return data is null
            ? ServiceResult<ProfileEditData>.NotFound("The user does not exist.")
            : ServiceResult<ProfileEditData>.Success(data);
    }

    public async Task<ServiceResult> UpdateAsync(
        ProfileUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await _db.Users
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);

        if (user is null)
        {
            return ServiceResult.NotFound("The user does not exist.");
        }

        if (user.IsBlocked)
        {
            return ServiceResult.Forbidden("A blocked user cannot change their profile.");
        }

        var displayName = request.DisplayName?.Trim() ?? string.Empty;

        if (displayName.Length < 2)
        {
            return ServiceResult.Invalid("The display name must be at least 2 characters.");
        }

        if (displayName.Length > ApplicationUser.DisplayNameMaxLength)
        {
            return ServiceResult.Invalid(
                $"The display name cannot be longer than {ApplicationUser.DisplayNameMaxLength} characters.");
        }

        var bio = string.IsNullOrWhiteSpace(request.Bio) ? null : request.Bio.Trim();

        if (bio is not null && bio.Length > ApplicationUser.BioMaxLength)
        {
            return ServiceResult.Invalid(
                $"The biography cannot be longer than {ApplicationUser.BioMaxLength} characters.");
        }

        var previousAvatar = user.AvatarFileName;
        string? newAvatar = null;

        if (request.Avatar is not null)
        {
            var validation = ValidateAvatar(request.Avatar);

            if (!validation.Succeeded)
            {
                return validation;
            }

            var extension = Path.GetExtension(request.Avatar.FileName).ToLowerInvariant();

            // The name and the content type come from whoever is uploading, so
            // the only thing that says what the file is, is the file.
            var content = await BufferAsync(request.Avatar.Content, cancellationToken);
            var header = new byte[ImageSignature.HeaderLength];
            var read = await content.ReadAsync(header, cancellationToken);
            content.Position = 0;

            if (!ImageSignature.Matches(header.AsSpan(0, read), extension))
            {
                return ServiceResult.Invalid(
                    "This file is not an image of the format its name claims.");
            }

            newAvatar = await _avatars.SaveAsync(content, extension, cancellationToken);
        }

        user.DisplayName = displayName;
        user.Bio = bio;

        if (newAvatar is not null)
        {
            user.AvatarFileName = newAvatar;
        }
        else if (request.RemoveAvatar)
        {
            user.AvatarFileName = null;
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // The row did not make it, so a picture written for it must not stay.
            if (newAvatar is not null)
            {
                await _avatars.DeleteAsync(newAvatar, CancellationToken.None);
            }

            throw;
        }

        // Only once the row is saved is the old picture safe to remove.
        var replaced = newAvatar is not null || request.RemoveAvatar;

        if (replaced && !string.IsNullOrEmpty(previousAvatar) && previousAvatar != user.AvatarFileName)
        {
            await _avatars.DeleteAsync(previousAvatar, cancellationToken);
        }

        _logger.LogInformation("User {UserId} updated their profile.", request.UserId);
        return ServiceResult.Success();
    }

    /// <summary>
    /// Returns a stream that can be rewound. Reading the signature consumes
    /// the first bytes, and a stream that cannot seek could not then be saved,
    /// so one is copied into memory first. The size limit has already been
    /// checked, which is what makes buffering safe here.
    /// </summary>
    private static async Task<Stream> BufferAsync(Stream content, CancellationToken cancellationToken)
    {
        if (content.CanSeek)
        {
            content.Position = 0;
            return content;
        }

        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;

        return buffer;
    }

    private ServiceResult ValidateAvatar(AvatarUpload avatar)
    {
        var errors = new List<string>();
        var extension = Path.GetExtension(avatar.FileName).ToLowerInvariant();

        if (extension.Length == 0)
        {
            errors.Add("The picture has no extension.");
        }
        else if (!_limits.AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(
                $"The format {extension} is not allowed. Allowed: {string.Join(", ", _limits.AllowedExtensions)}.");
        }

        if (!string.IsNullOrWhiteSpace(avatar.ContentType)
            && !_limits.AllowedContentTypes.Contains(avatar.ContentType, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add($"The content type {avatar.ContentType} is not allowed.");
        }

        if (avatar.SizeBytes <= 0)
        {
            errors.Add("The picture is empty.");
        }
        else if (avatar.SizeBytes > _limits.MaxFileSizeBytes)
        {
            errors.Add($"The picture is larger than {_limits.MaxFileSizeMegabytes:0.#} MB.");
        }

        return errors.Count == 0
            ? ServiceResult.Success()
            : ServiceResult.Invalid([.. errors]);
    }
}
