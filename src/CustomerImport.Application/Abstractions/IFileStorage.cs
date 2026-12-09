namespace CustomerImport.Application.Abstractions;

/// <summary>An uploaded file as stored: the name the storage chose, its size and its SHA-256 (lowercase hex).</summary>
public sealed record StoredFile(string StoredFileName, long SizeBytes, string Sha256);

/// <summary>
/// Keeps uploaded files. The storage picks every file name itself; user input is never used as a path.
/// </summary>
public interface IFileStorage
{
    /// <summary>
    /// Copies the content into a new file. Throws <see cref="Imports.FileTooLargeException"/> once more than
    /// <paramref name="maxBytes"/> bytes arrive, after removing the partial file.
    /// </summary>
    Task<StoredFile> SaveAsync(Stream content, long maxBytes, CancellationToken ct);

    /// <summary>Opens a stored file for one sequential read. Throws <see cref="FileNotFoundException"/> when it is gone.</summary>
    Stream OpenRead(string storedFileName);

    Task DeleteAsync(string storedFileName, CancellationToken ct);
}
