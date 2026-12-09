using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using Microsoft.Extensions.Options;

namespace CustomerImport.Infrastructure.Storage;

/// <summary>
/// Stores uploads in one directory on local disk (a shared volume in Docker). File names are always generated here,
/// never taken from the user, and every name coming back in is checked against that exact shape, so no path built
/// by this class can point outside the directory.
/// </summary>
public sealed partial class LocalFileStorage : IFileStorage
{
    private const int CopyBufferSize = 81920;
    private const int ReadBufferSize = 64 * 1024;

    private readonly string _directory;

    public LocalFileStorage(IOptions<ImportOptions> options)
    {
        _directory = Path.GetFullPath(options.Value.StoragePath);
        Directory.CreateDirectory(_directory);
    }

    public async Task<StoredFile> SaveAsync(Stream content, long maxBytes, CancellationToken ct)
    {
        var storedFileName = $"{Guid.CreateVersion7():N}.csv";
        var path = Path.Combine(_directory, storedFileName);

        try
        {
            var (sizeBytes, sha256) = await CopyAndHashAsync(content, path, maxBytes, ct);
            return new StoredFile(storedFileName, sizeBytes, sha256);
        }
        catch
        {
            // CopyAndHashAsync has closed the file by now, so it can be deleted. A partial file is never kept.
            File.Delete(path);
            throw;
        }
    }

    public Stream OpenRead(string storedFileName) =>
        new FileStream(
            PathOf(storedFileName),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            ReadBufferSize,
            FileOptions.SequentialScan | FileOptions.Asynchronous);

    public Task DeleteAsync(string storedFileName, CancellationToken ct)
    {
        // File.Delete does nothing when the file is already gone.
        File.Delete(PathOf(storedFileName));
        return Task.CompletedTask;
    }

    // Copies in fixed-size chunks and hashes the same bytes on the way, so the upload is read exactly once
    // and never held in memory.
    private static async Task<(long SizeBytes, string Sha256)> CopyAndHashAsync(
        Stream content, string path, long maxBytes, CancellationToken ct)
    {
        await using var file = new FileStream(
            path, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = new byte[CopyBufferSize];
        long sizeBytes = 0;
        int read;
        while ((read = await content.ReadAsync(buffer, ct)) > 0)
        {
            sizeBytes += read;
            if (sizeBytes > maxBytes)
            {
                throw new FileTooLargeException(maxBytes);
            }

            hash.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        return (sizeBytes, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private string PathOf(string storedFileName)
    {
        // The name is not echoed in the message: it may come from outside.
        if (!StoredFileNamePattern().IsMatch(storedFileName))
        {
            throw new ArgumentException("Not a stored file name.", nameof(storedFileName));
        }

        return Path.Combine(_directory, storedFileName);
    }

    // \z rather than $: $ would also accept the name followed by a newline.
    [GeneratedRegex(@"^[0-9a-f]{32}\.csv\z")]
    private static partial Regex StoredFileNamePattern();
}
