using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FunSend.Services.Storage;

/// <summary>Where <see cref="LocalVideoStorage"/> writes.</summary>
public class LocalVideoStorageOptions
{
    public const string SectionName = "VideoStorage";

    /// <summary>
    /// Folder the files are written to. A relative path is resolved against the
    /// content root of the application.
    ///
    /// The default is outside wwwroot on purpose: a video is served by the
    /// controller, which checks the visibility rule first, so a private video
    /// cannot be fetched with a direct link to a static file.
    /// </summary>
    public string RootPath { get; set; } = Path.Combine("App_Data", "videos");
}

/// <summary>
/// Keeps video files on the local disk under GUID names. The original file
/// name never reaches the file system, which removes path traversal and
/// collisions in one step, and the database keeps only the generated name.
/// </summary>
public class LocalVideoStorage : IVideoStorage
{
    private readonly LocalFileStore _store;

    public LocalVideoStorage(IOptions<LocalVideoStorageOptions> options, ILogger<LocalVideoStorage> logger)
    {
        _store = new LocalFileStore(options.Value.RootPath, logger);
    }

    public Task<string> SaveAsync(
        Stream content,
        string extension,
        CancellationToken cancellationToken = default)
        => _store.SaveAsync(content, extension, cancellationToken);

    public Task<Stream?> OpenReadAsync(
        string storedFileName,
        CancellationToken cancellationToken = default)
        => _store.OpenReadAsync(storedFileName, cancellationToken);

    public Task DeleteAsync(string storedFileName, CancellationToken cancellationToken = default)
        => _store.DeleteAsync(storedFileName, cancellationToken);

    public bool Exists(string storedFileName) => _store.Exists(storedFileName);
}
