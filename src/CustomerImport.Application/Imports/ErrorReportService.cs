using System.Globalization;
using System.Text;
using CustomerImport.Application.Abstractions;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Imports;

/// <summary>
/// Writes the error report of one import as CSV (RFC 4180, UTF-8 with BOM so Excel opens Turkish characters
/// correctly). Rows are read and written one at a time, so a report of a million rows needs constant memory.
/// The separator is "," by default; ";" is offered because Excel in a Turkish locale splits on it.
/// </summary>
public sealed class ErrorReportService(IImportErrorStore errors)
{
    private const int FlushEveryRows = 1000;
    private const int WriteBufferBytes = 16 * 1024;

    private static readonly string[] _columns = ["Row Number", "Error Type", "Error Codes", "Error Message", "Raw Data"];

    // true = write the BOM (the preamble) before the first byte.
    private static readonly UTF8Encoding _utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary>
    /// Turns the "delimiter" query value into the separator: "comma" (also when empty or missing) or "semicolon",
    /// case-insensitively. Called before anything is written, so a bad value can still become a 400.
    /// </summary>
    public static char ParseDelimiter(string? value)
    {
        if (string.IsNullOrEmpty(value) || string.Equals(value, "comma", StringComparison.OrdinalIgnoreCase))
        {
            return ',';
        }

        return string.Equals(value, "semicolon", StringComparison.OrdinalIgnoreCase)
            ? ';'
            : throw new InvalidQueryException(QueryErrorCodes.INVALID_DELIMITER, "Ayraç comma veya semicolon olmalıdır.");
    }

    /// <summary>
    /// The job must already be authorized and the separator must come from <see cref="ParseDelimiter"/>.
    /// The output stream stays open; the caller owns it.
    /// </summary>
    public async Task WriteCsvAsync(ImportJob job, char delimiter, Stream output, CancellationToken ct)
    {
        await using var writer = new StreamWriter(output, _utf8WithBom, WriteBufferBytes, leaveOpen: true)
        {
            NewLine = "\r\n",
        };

        await writer.WriteLineAsync(string.Join(delimiter, _columns));

        var written = 0;
        await foreach (var error in errors.StreamAsync(job.Id, ct))
        {
            await writer.WriteLineAsync(ToCsvLine(error, delimiter));

            // Without this the client would see nothing until the buffer fills; with it, bytes flow steadily.
            if (++written % FlushEveryRows == 0)
            {
                await writer.FlushAsync(ct);
            }
        }
    }

    // Raw Data is a CSV record from the uploaded file, so it is also neutralized after every separator inside it.
    private static string ToCsvLine(ImportRowErrorDto error, char delimiter) => string.Join(
        delimiter,
        error.RowNumber.ToString(CultureInfo.InvariantCulture),
        Quote(CsvCellSanitizer.Sanitize(error.ErrorType), delimiter),
        Quote(CsvCellSanitizer.Sanitize(string.Join(';', error.ErrorCodes)), delimiter),
        Quote(CsvCellSanitizer.Sanitize(error.ErrorMessage), delimiter),
        Quote(CsvCellSanitizer.SanitizeRawData(error.RawData), delimiter));

    // Neutralize formulas first, then quote: the leading ' is part of the text that gets quoted.
    private static string Quote(string text, char delimiter)
    {
        var needsQuotes = text.Contains(delimiter, StringComparison.Ordinal)
            || text.AsSpan().IndexOfAny("\"\r\n") >= 0
            || text.StartsWith(' ')
            || text.EndsWith(' ');
        return needsQuotes ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }
}
