using System.Security.Cryptography;
using CustomerImport.Application.Imports;
using CustomerImport.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace CustomerImport.UnitTests.Storage;

public sealed class LocalFileStorageTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"storage-tests-{Guid.NewGuid():N}");
    private readonly LocalFileStorage _storage;

    public LocalFileStorageTests()
    {
        _storage = new LocalFileStorage(Options.Create(new ImportOptions { StoragePath = _directory }));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Save_computes_sha256_and_size()
    {
        // Larger than one copy buffer, so the hash is built over several appends.
        var content = RandomNumberGenerator.GetBytes(200_000);

        var stored = await _storage.SaveAsync(new MemoryStream(content), maxBytes: 1_000_000, CancellationToken.None);

        Assert.Equal(content.Length, stored.SizeBytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), stored.Sha256);
        Assert.Matches("^[0-9a-f]{32}\\.csv$", stored.StoredFileName);

        await using var read = _storage.OpenRead(stored.StoredFileName);
        var copy = new MemoryStream();
        await read.CopyToAsync(copy);
        Assert.Equal(content, copy.ToArray());
    }

    [Fact]
    public async Task Save_over_limit_throws_and_removes_partial_file()
    {
        // The limit is passed only after the first 81,920-byte buffer was written, so a partial file did exist.
        var content = new byte[200_000];

        var error = await Assert.ThrowsAsync<FileTooLargeException>(
            () => _storage.SaveAsync(new MemoryStream(content), maxBytes: 100_000, CancellationToken.None));

        Assert.Equal(100_000, error.MaxBytes);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory));
    }

    [Theory]
    [InlineData("../x.csv")]
    [InlineData("..\\0123456789abcdef0123456789abcdef.csv")]
    [InlineData("sub/0123456789abcdef0123456789abcdef.csv")]
    [InlineData("C:\\temp\\0123456789abcdef0123456789abcdef.csv")]
    public void OpenRead_rejects_names_with_path_segments(string storedFileName)
    {
        Assert.Throws<ArgumentException>(() => _storage.OpenRead(storedFileName));
    }

    [Fact]
    public async Task Delete_removes_the_stored_file()
    {
        var stored = await _storage.SaveAsync(new MemoryStream([1, 2, 3]), maxBytes: 10, CancellationToken.None);

        await _storage.DeleteAsync(stored.StoredFileName, CancellationToken.None);

        Assert.Throws<FileNotFoundException>(() => _storage.OpenRead(stored.StoredFileName));
    }
}
