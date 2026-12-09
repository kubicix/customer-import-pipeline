using CustomerImport.Application.Imports;

namespace CustomerImport.Application.Abstractions;

/// <summary>
/// Reads customer CSV files as a stream of raw rows. Every method reads from the start of the stream it is given,
/// so a caller opens a fresh stream per call and stays the owner of it (the reader never disposes or seeks it).
/// </summary>
public interface ICsvCustomerReader
{
    /// <summary>Checks that the file has a header with every expected column. Throws <see cref="CsvFormatException"/> when it does not.</summary>
    Task ValidateHeaderAsync(Stream stream, CancellationToken ct);

    /// <summary>Counts the data records (header excluded) the same way <see cref="ReadAsync"/> numbers them.</summary>
    Task<int> CountRecordsAsync(Stream stream, CancellationToken ct);

    /// <summary>
    /// Streams the data records. RowNumber: header = 1, first data record = 2. Records numbered
    /// <paramref name="skipThroughRowNumber"/> or lower are parsed but not returned (resume after a checkpoint).
    /// </summary>
    IAsyncEnumerable<RawCustomerRow> ReadAsync(Stream stream, int skipThroughRowNumber, CancellationToken ct);
}
