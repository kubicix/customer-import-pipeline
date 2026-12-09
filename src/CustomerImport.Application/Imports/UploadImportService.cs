using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Imports;
using Microsoft.Extensions.Options;

namespace CustomerImport.Application.Imports;

/// <summary>
/// Accepts an uploaded CSV: stores it under a generated name, checks that it can be imported at all (not empty,
/// readable header), and creates a Pending job for the worker. A refused or failed upload leaves no file behind.
/// </summary>
public sealed class UploadImportService(
    IFileStorage storage,
    ICsvCustomerReader reader,
    IImportJobRepository jobs,
    ICurrentUser currentUser,
    IOptions<ImportOptions> options,
    TimeProvider timeProvider)
{
    private const int MaxFileNameLength = 255;
    private const string CsvExtension = ".csv";

    public async Task<ImportJobDto> UploadAsync(string originalFileName, Stream content, CancellationToken ct)
    {
        // The extension is checked on the full name: cutting a long name first would remove the ".csv" suffix.
        var cleanName = ToCleanFileName(originalFileName);

        // Checked before anything is written, so a wrong file type costs no disk space.
        if (!cleanName.EndsWith(CsvExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidUploadException(
                UploadErrorCodes.UNSUPPORTED_FILE_TYPE, "Yalnızca .csv uzantılı dosyalar yüklenebilir.");
        }

        var fileName = ToDisplayFileName(cleanName);

        // Throws FileTooLargeException (and removes the partial file) once the limit is crossed.
        var stored = await storage.SaveAsync(content, options.Value.MaxFileSizeBytes, ct);

        try
        {
            await EnsureImportableAsync(stored, ct);
            var job = await CreateJobAsync(fileName, stored, ct);
            return ImportJobDto.From(job);
        }
        catch
        {
            // Whatever failed after the save (refused file, cancelled request, database error), no orphan file stays.
            // CancellationToken.None: the cleanup must run even when the request itself was cancelled.
            await storage.DeleteAsync(stored.StoredFileName, CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// The original name is for display only and is never used as a path. Backslashes are turned into slashes first,
    /// because on Linux Path.GetFileName splits only on '/', and "..\..\evil.csv" must still become "evil.csv".
    /// </summary>
    private static string ToCleanFileName(string originalFileName)
    {
        var name = Path.GetFileName(originalFileName.Replace('\\', '/'));
        return string.Concat(name.Where(c => !char.IsControl(c))).Trim();
    }

    /// <summary>Cuts a long name to the column width but keeps the ".csv" suffix (the name is already known to have it).</summary>
    private static string ToDisplayFileName(string cleanName)
    {
        if (cleanName.Length <= MaxFileNameLength)
        {
            return cleanName;
        }

        var extensionStart = cleanName.Length - CsvExtension.Length;
        return TextTruncation.Truncate(cleanName[..extensionStart], MaxFileNameLength - CsvExtension.Length)
            + cleanName[extensionStart..];
    }

    private async Task EnsureImportableAsync(StoredFile stored, CancellationToken ct)
    {
        if (stored.SizeBytes == 0)
        {
            throw new InvalidUploadException(ImportFailureCodes.EMPTY_FILE, "Dosya boş.");
        }

        try
        {
            // A fresh stream: the upload stream is already read to the end. It is closed before the file is deleted.
            await using var stream = storage.OpenRead(stored.StoredFileName);
            await reader.ValidateHeaderAsync(stream, ct);
        }
        catch (CsvFormatException ex)
        {
            throw new InvalidUploadException(ex.Code, ex.Message);
        }
    }

    private async Task<ImportJob> CreateJobAsync(string fileName, StoredFile stored, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var jobNumber = await jobs.NextJobNumberAsync(now, ct);

        var job = ImportJob.Create(
            Guid.CreateVersion7(),
            jobNumber,
            fileName,
            stored.StoredFileName,
            stored.SizeBytes,
            stored.Sha256,
            currentUser.Id,
            now);

        await jobs.AddAsync(job, ct);
        return job;
    }
}
