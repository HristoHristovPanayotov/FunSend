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
        AllowedExtensions = [".jpg", ".png"],
        AllowedContentTypes = ["image/jpeg", "image/png"]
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

    private static AvatarUpload Picture(
        string fileName = "face.jpg",
        string? contentType = "image/jpeg",
        long sizeBytes = 500)
        => new(fileName, contentType, sizeBytes, new MemoryStream(Encoding.UTF8.GetBytes("bytes")));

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
