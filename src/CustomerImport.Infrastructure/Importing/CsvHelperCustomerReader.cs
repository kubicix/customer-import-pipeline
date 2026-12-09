using System.Runtime.CompilerServices;
using System.Text;
using CsvHelper;
using CustomerImport.Application.Abstractions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CsvFormatException = CustomerImport.Application.Imports.CsvFormatException;

namespace CustomerImport.Infrastructure.Importing;

/// <summary>
/// Streams customer CSV files with CsvHelper. All three public methods open the file through
/// <see cref="CreateCsvReaderAsync"/>, so the count and the rows always follow the same rules.
/// </summary>
public sealed class CsvHelperCustomerReader : ICsvCustomerReader
{
    private const int HeaderRowNumber = 1;
    private const int MaxRawLineLength = 4000;

    // Memory guards: a worker has 512 MB and files reach 500 MB, so neither a header nor a record may grow without limit.
    private const int MaxHeaderLength = 64 * 1024;
    private const int MaxRecordSizeBytes = 1024 * 1024;

    // The order matters: it is the order of the fields in RawCustomerRow.
    private static readonly string[] _expectedColumns =
    [
        "Customer ID", "First Name", "Last Name", "National ID", "Email", "Phone", "Birth Date", "Created Date",
    ];

    public async Task ValidateHeaderAsync(Stream stream, CancellationToken ct)
    {
        using var session = await CreateCsvReaderAsync(stream, ct);
    }

    public async Task<int> CountRecordsAsync(Stream stream, CancellationToken ct)
    {
        using var session = await CreateCsvReaderAsync(stream, ct);

        var count = 0;
        while (await session.ReadRecordAsync(ct))
        {
            count++;
        }

        return count;
    }

    public async IAsyncEnumerable<RawCustomerRow> ReadAsync(
        Stream stream,
        int skipThroughRowNumber,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var session = await CreateCsvReaderAsync(stream, ct);

        var rowNumber = HeaderRowNumber;
        while (await session.ReadRecordAsync(ct))
        {
            rowNumber++;
            if (rowNumber <= skipThroughRowNumber)
            {
                continue;
            }

            yield return session.ToRow(rowNumber);
        }
    }

    // The one place that decides how a file is decoded and split: strict UTF-8, the separator of the header line,
    // blank lines skipped. The header line is read here by hand because the separator must be known before CsvHelper starts.
    private static async Task<CsvSession> CreateCsvReaderAsync(Stream stream, CancellationToken ct)
    {
        var text = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: -1,
            leaveOpen: true);

        try
        {
            var headerLine = await ReadHeaderLineAsync(text, ct);
            var options = CreateOptions(CsvDelimiterDetector.Detect(headerLine));
            var headerNames = ReadHeaderNames(headerLine, options);
            var columnIndexes = MapColumns(headerNames);
            var csv = CsvReader.Create(text, options with { HasHeader = false }, leaveOpen: true);
            return new CsvSession(text, csv, headerNames.Count, columnIndexes);
        }
        catch
        {
            text.Dispose();
            throw;
        }
    }

    private static CsvReaderOptions CreateOptions(char separator) =>
        CsvReaderOptions.Default with
        {
            Separator = separator,
            HasHeader = true,
            SkipEmptyLines = true,
            AllowLineBreaksInQuotes = true,
            CommentPrefix = null,
            TrimWhitespace = false,
            FieldCountMismatch = CsvFieldCountHandling.Allow,
            MalformedData = CsvMalformedDataHandling.Recover,
            IncludeValuesInExceptions = false,
            MaxRecordSize = MaxRecordSizeBytes,
        };

    private static async Task<string> ReadHeaderLineAsync(StreamReader text, CancellationToken ct)
    {
        try
        {
            return await ReadFirstNonEmptyLineAsync(text, ct)
                ?? throw new CsvFormatException(ImportFailureCodes.EMPTY_FILE, "Dosya boş: başlık satırı bulunamadı.");
        }
        catch (Exception ex) when (IsInvalidEncoding(ex))
        {
            throw InvalidEncoding();
        }
    }

    // Reads one character at a time (the StreamReader buffers, so this is cheap) so the line length can be capped.
    // After "\r" the "\n" of a "\r\n" pair stays in the reader; CsvHelper skips it as an empty line.
    private static async Task<string?> ReadFirstNonEmptyLineAsync(StreamReader text, CancellationToken ct)
    {
        var line = new StringBuilder();
        var buffer = new char[1];

        while (await text.ReadAsync(buffer.AsMemory(), ct) > 0)
        {
            var c = buffer[0];
            if (c is '\r' or '\n')
            {
                if (line.Length > 0)
                {
                    return line.ToString();
                }
            }
            else if (line.Length >= MaxHeaderLength)
            {
                throw new CsvFormatException(ImportFailureCodes.INVALID_HEADER, "Başlık satırı çok uzun.");
            }
            else
            {
                line.Append(c);
            }
        }

        return line.Length > 0 ? line.ToString() : null;
    }

    private static IReadOnlyList<string> ReadHeaderNames(string headerLine, CsvReaderOptions options)
    {
        using var headerReader = CsvReader.FromText(headerLine, options);
        return headerReader.Headers;
    }

    // Position of each expected column in the file's header, in _expectedColumns order.
    private static int[] MapColumns(IReadOnlyList<string> headerNames)
    {
        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < headerNames.Count; i++)
        {
            positions.TryAdd(headerNames[i].Trim(), i);
        }

        var missing = _expectedColumns.Where(name => !positions.ContainsKey(name)).ToArray();
        if (missing.Length > 0)
        {
            throw new CsvFormatException(
                ImportFailureCodes.INVALID_HEADER,
                $"Başlık satırında eksik kolon(lar): {string.Join(", ", missing)}");
        }

        return _expectedColumns.Select(name => positions[name]).ToArray();
    }

    // The decoder's exception can arrive as is or wrapped by CsvHelper.
    private static bool IsInvalidEncoding(Exception ex)
    {
        for (var inner = ex; inner is not null; inner = inner.InnerException)
        {
            if (inner is DecoderFallbackException)
            {
                return true;
            }
        }

        return false;
    }

    private static CsvFormatException InvalidEncoding() =>
        new(ImportFailureCodes.INVALID_ENCODING, "Dosya geçerli bir UTF-8 kodlamasında değil.");

    /// <summary>An open file: the CsvHelper reader positioned after the header, plus where each column lives.</summary>
    private sealed class CsvSession(StreamReader text, CsvReader csv, int headerFieldCount, int[] columnIndexes) : IDisposable
    {
        // CountRecordsAsync and ReadAsync both advance through here, so they cannot disagree about what a record is.
        public async Task<bool> ReadRecordAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await csv.ReadAsync(ct);
            }
            catch (Exception ex) when (IsInvalidEncoding(ex))
            {
                throw InvalidEncoding();
            }
            catch (CsvHelper.CsvFormatException)
            {
                // With MalformedData = Recover, the only way CsvHelper throws this is a record over MaxRecordSize,
                // typically an unclosed quote that swallows the rest of the file.
                throw new CsvFormatException(
                    ImportFailureCodes.RECORD_TOO_LARGE,
                    "Bir kayıt 1 MB sınırını aşıyor; kapanmamış bir tırnak olabilir.");
            }
        }

        public RawCustomerRow ToRow(int rowNumber)
        {
            // PostgreSQL text cannot store U+0000, so the raw line shows it as U+FFFD. The fields keep it, so the rules
            // still reject a NUL in any validated column.
            var rawLine = TextTruncation.Truncate(
                Encoding.UTF8.GetString(csv.RawRecord).TrimEnd().Replace('\0', '�'),
                MaxRawLineLength);

            return new RawCustomerRow(
                rowNumber,
                Field(0),
                Field(1),
                Field(2),
                Field(3),
                Field(4),
                Field(5),
                Field(6),
                Field(7),
                rawLine,
                csv.FieldCount == headerFieldCount ? null : RowErrorCodes.COLUMN_COUNT_MISMATCH);
        }

        // Null when the record is too short to have this column.
        private string? Field(int expectedColumn)
        {
            var index = columnIndexes[expectedColumn];
            return index < csv.FieldCount ? csv.GetString(index) : null;
        }

        public void Dispose()
        {
            csv.Dispose();
            text.Dispose();
        }
    }
}
