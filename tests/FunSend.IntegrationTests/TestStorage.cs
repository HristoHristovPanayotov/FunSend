using FunSend.Services.Storage;

namespace FunSend.IntegrationTests;

/// <summary>
/// Storage in memory. The database is the real thing in these tests; the disk
/// is not, because what is under test is the SQL the services generate.
/// </summary>
public class TestStorage : IVideoStorage, IAvatarStorage
{
    private readonly Dictionary<string, byte[]> _files = [];

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public List<string> Deleted { get; } = [];

    public async Task<string> SaveAsync(
        Stream content,
        string extension,
        CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);

        var name = $"{Guid.NewGuid():N}{extension}";
        _files[name] = buffer.ToArray();

        return name;
    }

    public Task<Stream?> OpenReadAsync(
        string storedFileName,
        CancellationToken cancellationToken = default)
        => Task.FromResult<Stream?>(_files.TryGetValue(storedFileName, out var bytes)
            ? new MemoryStream(bytes)
            : null);

    public Task DeleteAsync(string storedFileName, CancellationToken cancellationToken = default)
    {
        Deleted.Add(storedFileName);
        _files.Remove(storedFileName);

        return Task.CompletedTask;
    }

    public bool Exists(string storedFileName) => _files.ContainsKey(storedFileName);
}
