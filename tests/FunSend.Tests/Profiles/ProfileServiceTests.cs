using System.Text;
using FunSend.Services.Common;
using FunSend.Services.Profiles;
using FunSend.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FunSend.Tests.Profiles;

[TestFixture]
public class ProfileServiceTests : DatabaseTestBase
{
    private InMemoryAvatarStorage _avatars = null!;
    private ProfileService _service = null!;

    private static readonly AvatarUploadLimits Limits = new()
    {
        MaxFileSizeBytes = 1000,
        AllowedExtensions = [".jpg", ".png", ".webp"],
        AllowedContentTypes = ["image/jpeg", "image/png", "image/webp"]
    };

    [SetUp]
    public void SetUpService()
    {
        _avatars = new InMemoryAvatarStorage();

        _service = new ProfileService(
            Db,
            _avatars,
            Options.Create(Limits),
            NullLogger<ProfileService>.Instance);
    }

    /// <summary>
    /// A picture whose bytes really do start with the signature of the format
    /// its name claims, since the service checks that now.
    /// </summary>
    private static AvatarUpload Picture(
        string fileName = "face.jpg",
        string? contentType = "image/jpeg",
        long sizeBytes = 500)
        => new(fileName, contentType, sizeBytes, new MemoryStream(BytesFor(fileName)));

    private static byte[] BytesFor(string fileName)
    {
        var body = Encoding.UTF8.GetBytes(" padding to make it longer than a header");

        byte[] header = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D],
            ".jpg" or ".jpeg" => [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46, 0, 1],
            ".webp" => [0x52, 0x49, 0x46, 0x46, 0x24, 0, 0, 0, 0x57, 0x45, 0x42, 0x50],
            _ => [0x4D, 0x5A, 0x90, 0, 0x03, 0, 0, 0, 0x04, 0, 0, 0]
        };

        return [.. header, .. body];
    }

    /// <summary>A file named like an image whose bytes are something else.</summary>
    private static AvatarUpload Mislabelled(
        string fileName = "face.jpg",
        string? contentType = "image/jpeg")
        => new(
            fileName,
            contentType,
            500,
            new MemoryStream([0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00]));

    [Test]
    public async Task The_edit_form_is_filled_from_the_stored_profile()
    {
        var user = AddUser("user", "The Author");
        user.Bio = "A short text";
        Db.SaveChanges();

        var result = await _service.GetForEditAsync(user.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(result.Value!.DisplayName, Is.EqualTo("The Author"));
            Assert.That(result.Value.Bio, Is.EqualTo("A short text"));
        });
    }

    [Test]
    public async Task A_user_who_does_not_exist_is_NotFound()
    {
        var result = await _service.GetForEditAsync("ghost");

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
    }

    [Test]
    public async Task The_display_name_and_biography_are_saved_trimmed()
    {
        var user = AddUser("user", "Old Name");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "  New Name  ",
            Bio = "  About me  "
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Users.Single().DisplayName, Is.EqualTo("New Name"));
            Assert.That(Db.Users.Single().Bio, Is.EqualTo("About me"));
        });
    }

    [Test]
    public async Task An_empty_biography_is_stored_as_null()
    {
        var user = AddUser("user");
        user.Bio = "Something";
        Db.SaveChanges();

        await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Bio = "   "
        });

        Assert.That(Db.Users.Single().Bio, Is.Null);
    }

    [TestCase("")]
    [TestCase("x")]
    [TestCase("   ")]
    public async Task A_display_name_shorter_than_two_characters_is_refused(string name)
    {
        var user = AddUser("user", "Old Name");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = name
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(Db.Users.Single().DisplayName, Is.EqualTo("Old Name"));
        });
    }

    [Test]
    public async Task A_blocked_user_cannot_change_their_profile()
    {
        var user = AddUser("user", "Old Name", isBlocked: true);

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "New Name"
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Forbidden));
            Assert.That(Db.Users.Single().DisplayName, Is.EqualTo("Old Name"));
        });
    }

    [Test]
    public async Task A_picture_is_stored_and_written_on_the_user()
    {
        var user = AddUser("user");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture()
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(_avatars.Files, Has.Count.EqualTo(1));
            Assert.That(Db.Users.Single().AvatarFileName, Is.EqualTo(_avatars.Files.Keys.Single()));
        });
    }

    [Test]
    public async Task Replacing_a_picture_deletes_the_previous_one()
    {
        var user = AddUser("user");

        await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture()
        });

        var first = Db.Users.Single().AvatarFileName!;

        await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture("other.png", "image/png")
        });

        Assert.Multiple(() =>
        {
            Assert.That(_avatars.Deleted, Does.Contain(first));
            Assert.That(_avatars.Files, Has.Count.EqualTo(1), "only the new picture should remain");
            Assert.That(Db.Users.Single().AvatarFileName, Is.Not.EqualTo(first));
        });
    }

    [Test]
    public async Task The_picture_can_be_removed_without_uploading_another()
    {
        var user = AddUser("user");

        await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture()
        });

        var stored = Db.Users.Single().AvatarFileName!;

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            RemoveAvatar = true
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Users.Single().AvatarFileName, Is.Null);
            Assert.That(_avatars.Deleted, Does.Contain(stored));
        });
    }

    [Test]
    public async Task Saving_without_a_picture_keeps_the_current_one()
    {
        var user = AddUser("user");

        await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture()
        });

        var stored = Db.Users.Single().AvatarFileName;

        await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Another Name"
        });

        Assert.Multiple(() =>
        {
            Assert.That(Db.Users.Single().AvatarFileName, Is.EqualTo(stored));
            Assert.That(_avatars.Deleted, Is.Empty);
        });
    }

    [TestCase("face.gif", "image/gif")]
    [TestCase("face.exe", null)]
    [TestCase("face", null)]
    public async Task A_format_that_is_not_allowed_is_refused_without_being_written(
        string fileName,
        string? contentType)
    {
        var user = AddUser("user");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture(fileName, contentType)
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(_avatars.SaveCount, Is.Zero);
        });
    }

    [Test]
    public async Task A_picture_over_the_size_limit_is_refused()
    {
        var user = AddUser("user");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture(sizeBytes: 1001)
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(_avatars.SaveCount, Is.Zero);
        });
    }

    [Test]
    public async Task An_empty_picture_is_refused()
    {
        var user = AddUser("user");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture(sizeBytes: 0)
        });

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
    }

    [Test]
    public async Task A_file_that_is_not_really_an_image_is_refused()
    {
        var user = AddUser("user");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Mislabelled()
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(result.FirstError, Does.Contain("not an image"));
            Assert.That(_avatars.SaveCount, Is.Zero, "nothing may reach storage");
            Assert.That(Db.Users.Single().AvatarFileName, Is.Null);
        });
    }

    [Test]
    public async Task A_png_renamed_to_jpg_is_refused()
    {
        var user = AddUser("user");

        // Real image bytes, wrong extension: the formats have to agree.
        var png = Picture("real.png", "image/png");
        var renamed = new AvatarUpload("real.jpg", "image/jpeg", png.SizeBytes, png.Content);

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = renamed
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(_avatars.SaveCount, Is.Zero);
        });
    }

    [TestCase("face.png", "image/png")]
    [TestCase("face.webp", "image/webp")]
    public async Task Every_allowed_format_is_accepted_when_the_bytes_agree(
        string fileName,
        string contentType)
    {
        var user = AddUser("user");

        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Name",
            Avatar = Picture(fileName, contentType)
        });

        Assert.That(result.Succeeded, Is.True, result.FirstError);
    }

    [Test]
    public async Task Updating_a_user_who_does_not_exist_is_NotFound()
    {
        var result = await _service.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = "ghost",
            DisplayName = "Name"
        });

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
    }
}
