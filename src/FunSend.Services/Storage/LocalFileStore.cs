using Microsoft.Extensions.Logging;

namespace FunSend.Services.Storage;

/// <summary>
/// The disk work shared by every local store: write under a generated name,
/// read back, delete, and refuse anything that is not a bare file name inside
/// the store's own folder.
///
/// Videos and avatars both need this, and they need it to behave identically,
/// so it is written once here instead of once per store.
/// </summary>
public sealed class LocalFileStore
{
    private const int BufferSize = 81920;

    private readonly string _rootPath;
    private readonly ILogger _logger;

    public LocalFileStore(string rootPath, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        _rootPath = Path.GetFullPath(rootPath);
        _logger = logger;
    }

    public string RootPath => _rootPath;

    public async Task<string> SaveAsync(
        Stream content,
        string extension,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (string.IsNullOrWhiteSpace(extension) || !extension.StartsWith('.'))
        {
            throw new ArgumentException("The extension must start with a dot.", nameof(extension));
        }

        Directory.CreateDirectory(_rootPath);

        var storedFileName = $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
        var fullPath = Path.Combine(_rootPath, storedFileName);

        try
        {
            await using var target = new FileStream(
                fullPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                useAsync: true);

            await content.CopyToAsync(target, cancellationToken);
        }
        catch
        {
            // Never leave half a file behind for a row that will not be written.
            TryDelete(fullPath);
            throw;
        }

        _logger.LogInformation("Stored file {StoredFileName}.", storedFileName);
        return storedFileName;
    }

    public Task<Stream?> OpenReadAsync(
        string storedFileName,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolve(storedFileName, out var fullPath) || !File.Exists(fullPath))
        {
            return Task.FromResult<Stream?>(null);
        }

        Stream stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            useAsync: true);

        return Task.FromResult<Stream?>(stream);
    }

    public Task DeleteAsync(string storedFileName, CancellationToken cancellationToken = default)
    {
        if (TryResolve(storedFileName, out var fullPath))
        {
            TryDelete(fullPath);
        }

        return Task.CompletedTask;
    }

    public bool Exists(string storedFileName)
        => TryResolve(storedFileName, out var fullPath) && File.Exists(fullPath);

    /// <summary>
    /// Turns a stored name into a full path, refusing anything that is not a
    /// bare file name directly inside the store's folder.
    /// </summary>
    private bool TryResolve(string storedFileName, out string fullPath)
    {
        fullPath = string.Empty;

        if (string.IsNullOrWhiteSpace(storedFileName))
        {
            return false;
        }

        if (storedFileName != Path.GetFileName(storedFileName))
        {
            _logger.LogWarning("Refused a stored file name that is a path: {StoredFileName}.", storedFileName);
            return false;
        }

        var candidate = Path.GetFullPath(Path.Combine(_rootPath, storedFileName));

        if (!candidate.StartsWith(_rootPath, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Refused a stored file name outside the storage folder: {StoredFileName}.",
                storedFileName);

            return false;
        }

        fullPath = candidate;
        return true;
    }

    private void TryDelete(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete {FullPath}.", fullPath);
        }
    }
}
