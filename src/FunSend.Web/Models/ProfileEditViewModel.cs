using System.ComponentModel.DataAnnotations;
using FunSend.Data.Entities;

namespace FunSend.Web.Models;

/// <summary>
/// The profile edit form. The annotations drive the client-side messages and
/// <see cref="Services.Profiles.IProfileService"/> checks the same rules again
/// on the server.
/// </summary>
public class ProfileEditViewModel
{
    [Required(ErrorMessage = "A display name is required.")]
    [StringLength(ApplicationUser.DisplayNameMaxLength, MinimumLength = 2,
        ErrorMessage = "The display name must be between {2} and {1} characters.")]
    [Display(Name = "Display name")]
    public string DisplayName { get; set; } = string.Empty;

    [StringLength(ApplicationUser.BioMaxLength,
        ErrorMessage = "The biography cannot be longer than {1} characters.")]
    [Display(Name = "About you")]
    public string? Bio { get; set; }

    [Display(Name = "Profile picture")]
    public IFormFile? Avatar { get; set; }

    [Display(Name = "Remove the current picture")]
    public bool RemoveAvatar { get; set; }

    /// <summary>The picture currently stored, so the form can show it.</summary>
    public string? CurrentAvatarFileName { get; set; }

    public double MaxAvatarMegabytes { get; set; }

    public string AllowedAvatarExtensions { get; set; } = string.Empty;
}
