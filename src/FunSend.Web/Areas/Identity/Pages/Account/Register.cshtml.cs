using System.ComponentModel.DataAnnotations;
using FunSend.Data.Constants;
using FunSend.Data.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FunSend.Web.Areas.Identity.Pages.Account;

/// <summary>
/// Registration, replacing the page that comes with Identity UI for two
/// reasons the default page cannot cover.
///
/// First, FunSend needs a display name: it is a required column on
/// AspNetUsers and it is what appears next to every video, so it has to be
/// asked for at registration rather than left empty.
///
/// Second, a new account needs its roles. Without them a user who has just
/// registered cannot upload anything, which is the first thing the concept
/// says a registered user may do.
/// </summary>
[AllowAnonymous]
public class RegisterModel : PageModel
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IUserStore<ApplicationUser> _userStore;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly ILogger<RegisterModel> _logger;

    public RegisterModel(
        UserManager<ApplicationUser> userManager,
        IUserStore<ApplicationUser> userStore,
        SignInManager<ApplicationUser> signInManager,
        ILogger<RegisterModel> logger)
    {
        _userManager = userManager;
        _userStore = userStore;
        _signInManager = signInManager;
        _logger = logger;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string? ReturnUrl { get; set; }

    public class InputModel
    {
        [Required(ErrorMessage = "An email address is required.")]
        [EmailAddress(ErrorMessage = "This is not a valid email address.")]
        [Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "A display name is required.")]
        [StringLength(ApplicationUser.DisplayNameMaxLength, MinimumLength = 2,
            ErrorMessage = "The display name must be between {2} and {1} characters.")]
        [Display(Name = "Display name")]
        public string DisplayName { get; set; } = string.Empty;

        [Required(ErrorMessage = "A password is required.")]
        [StringLength(100, MinimumLength = 8,
            ErrorMessage = "The password must be at least {2} characters.")]
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string Password { get; set; } = string.Empty;

        [DataType(DataType.Password)]
        [Display(Name = "Repeat the password")]
        [Compare(nameof(Password), ErrorMessage = "The two passwords do not match.")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public void OnGet(string? returnUrl = null) => ReturnUrl = returnUrl;

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var user = new ApplicationUser
        {
            DisplayName = Input.DisplayName.Trim(),
            CreatedAt = DateTime.UtcNow,
            EmailConfirmed = true
        };

        await _userStore.SetUserNameAsync(user, Input.Email, CancellationToken.None);
        await ((IUserEmailStore<ApplicationUser>)_userStore)
            .SetEmailAsync(user, Input.Email, CancellationToken.None);

        var created = await _userManager.CreateAsync(user, Input.Password);

        if (!created.Succeeded)
        {
            foreach (var error in created.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }

            return Page();
        }

        // The concept says a registered user may upload, so a new account gets
        // both roles. Viewer alone would leave the upload page unreachable.
        await _userManager.AddToRolesAsync(user, [RoleNames.Viewer, RoleNames.Creator]);

        _logger.LogInformation("A new account was created for {Email}.", Input.Email);

        await _signInManager.SignInAsync(user, isPersistent: false);

        return LocalRedirect(returnUrl ?? Url.Content("~/"));
    }
}
