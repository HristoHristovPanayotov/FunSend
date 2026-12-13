using FunSend.Services.Storage;

namespace FunSend.Tests.TestDoubles;

/// <summary>Avatar storage that keeps the bytes in a dictionary.</summary>
public class InMemoryAvatarStorage : IAvatarStorage
{
    private readonly Dictionary<string, byte[]> _files = [];

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public int SaveCount { get; private set; }

    public List<string> Deleted { get; } = [];

    public async Task<string> SaveAsync(
        Stream content,
        string extension,
        CancellationToken cancellationToken = default)
    {
        SaveCount++;

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);

        var name = $"{Guid.NewGuid():N}{extension}";
        _files[name] = buffer.ToArray();

        return name;
    }

    public Task DeleteAsync(string storedFileName, CancellationToken cancellationToken = default)
    {
        Deleted.Add(storedFileName);
        _files.Remove(storedFileName);

        return Task.CompletedTask;
    }

    public bool Exists(string storedFileName) => _files.ContainsKey(storedFileName);
}
