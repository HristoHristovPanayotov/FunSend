using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FunSend.Services.Storage;

/// <summary>
/// Where profile pictures are kept. Separate from <see cref="IVideoStorage"/>
/// because the two have different rules: a video is private until the
/// visibility rule says otherwise, while an avatar is part of a public profile
/// and is served as a static file.
/// </summary>
public interface IAvatarStorage
{
    /// <summary>Writes the picture under a generated name and returns that name.</summary>
    Task<string> SaveAsync(Stream content, string extension, CancellationToken cancellationToken = default);

    /// <summary>Removes a picture. Does nothing when it is already gone.</summary>
    Task DeleteAsync(string storedFileName, CancellationToken cancellationToken = default);

    bool Exists(string storedFileName);
}

/// <summary>Where <see cref="LocalAvatarStorage"/> writes.</summary>
public class LocalAvatarStorageOptions
{
    public const string SectionName = "AvatarStorage";

    /// <summary>
    /// Inside wwwroot, unlike the videos: a profile picture is public by
    /// definition, so letting the static file middleware serve it saves a
    /// controller action and a database round trip per picture.
    /// </summary>
    public string RootPath { get; set; } = Path.Combine("wwwroot", "uploads", "avatars");

    /// <summary>The URL prefix the views build the img src from.</summary>
    public string PublicPath { get; set; } = "/uploads/avatars";
}

/// <inheritdoc cref="IAvatarStorage"/>
public class LocalAvatarStorage : IAvatarStorage
{
    private readonly LocalFileStore _store;

    public LocalAvatarStorage(
        IOptions<LocalAvatarStorageOptions> options,
        ILogger<LocalAvatarStorage> logger)
    {
        _store = new LocalFileStore(options.Value.RootPath, logger);
    }

    public Task<string> SaveAsync(
        Stream content,
        string extension,
        CancellationToken cancellationToken = default)
        => _store.SaveAsync(content, extension, cancellationToken);

    public Task DeleteAsync(string storedFileName, CancellationToken cancellationToken = default)
        => _store.DeleteAsync(storedFileName, cancellationToken);

    public bool Exists(string storedFileName) => _store.Exists(storedFileName);
}
