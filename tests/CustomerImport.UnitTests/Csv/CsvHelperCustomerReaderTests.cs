using System.Globalization;
using System.Text;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;
using CustomerImport.Infrastructure.Importing;

namespace CustomerImport.UnitTests.Csv;

public class CsvHelperCustomerReaderTests
{
    private const string Header = "Customer ID,First Name,Last Name,National ID,Email,Phone,Birth Date,Created Date";

    private readonly CsvHelperCustomerReader _reader = new();

    [Fact]
    public async Task Reads_rows_with_row_numbers_starting_at_two()
    {
        var line1 = "C-1,Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05";
        var line2 = "C-2,Mehmet,Kaya,11111111110,mehmet@example.com,05329876543,1985-11-30,2024-02-10";
        var file = Utf8($"{Header}\r\n{line1}\r\n{line2}\r\n");

        var rows = await ReadAllAsync(file);

        Assert.Equal([2, 3], rows.Select(r => r.RowNumber));
        var first = rows[0];
        Assert.Equal("C-1", first.CustomerId);
        Assert.Equal("Ayşe", first.FirstName);
        Assert.Equal("Yılmaz", first.LastName);
        Assert.Equal("10000000146", first.NationalId);
        Assert.Equal("ayse@example.com", first.Email);
        Assert.Equal("05321234567", first.Phone);
        Assert.Equal("1990-04-15", first.BirthDate);
        Assert.Equal("2024-01-05", first.CreatedDate);
        Assert.Equal(line1, first.RawLine);
        Assert.Null(first.StructuralErrorCode);
        Assert.Equal(line2, rows[1].RawLine);
    }

    [Fact]
    public async Task Semicolon_delimited_file_with_bom_is_read()
    {
        var text = $"{Header.Replace(',', ';')}\r\nC-1;Ayşe;Yılmaz;10000000146;ayse@example.com;05321234567;15.04.1990;05.01.2024\r\n";
        var file = Utf8(text, withBom: true);

        var rows = await ReadAllAsync(file);

        var row = Assert.Single(rows);
        Assert.Equal("C-1", row.CustomerId);
        Assert.Equal("ayse@example.com", row.Email);
        Assert.Equal("15.04.1990", row.BirthDate);
        Assert.Null(row.StructuralErrorCode);
    }

    [Fact]
    public async Task Header_is_matched_case_insensitively_and_in_any_order()
    {
        var header = "email, FIRST NAME ,Customer ID,Created Date,Birth Date,Phone,National ID,Last Name,Notes";
        var file = Utf8($"{header}\n" +
                        "ayse@example.com,Ayşe,C-1,2024-01-05,1990-04-15,05321234567,10000000146,Yılmaz,ignored\n");

        var rows = await ReadAllAsync(file);

        var row = Assert.Single(rows);
        Assert.Equal("C-1", row.CustomerId);
        Assert.Equal("Ayşe", row.FirstName);
        Assert.Equal("Yılmaz", row.LastName);
        Assert.Equal("10000000146", row.NationalId);
        Assert.Equal("ayse@example.com", row.Email);
        Assert.Equal("2024-01-05", row.CreatedDate);
        Assert.Null(row.StructuralErrorCode);
    }

    [Fact]
    public async Task Missing_header_column_throws_INVALID_HEADER_naming_the_column()
    {
        var file = Utf8("Customer ID,First Name,Last Name,Phone,Birth Date,Created Date\nC-1,Ayşe,Yılmaz,05321234567,1990-04-15,2024-01-05\n");

        var onValidate = await Assert.ThrowsAsync<CsvFormatException>(
            () => _reader.ValidateHeaderAsync(file, CancellationToken.None));
        var onRead = await Assert.ThrowsAsync<CsvFormatException>(() => ReadAllAsync(Utf8("Customer ID\nC-1\n")));

        Assert.Equal(ImportFailureCodes.INVALID_HEADER, onValidate.Code);
        Assert.Contains("National ID", onValidate.Message);
        Assert.Contains("Email", onValidate.Message);
        Assert.DoesNotContain("Phone", onValidate.Message);
        Assert.DoesNotContain("C-1", onValidate.Message);
        Assert.Equal(ImportFailureCodes.INVALID_HEADER, onRead.Code);
    }

    [Fact]
    public async Task Quoted_field_with_comma_and_newline_is_one_record()
    {
        var file = Utf8($"{Header}\n" +
                        "C-1,\"Ayşe, Nur\",\"Yılmaz\nKaya\",10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05\n" +
                        "C-2,Mehmet,Kaya,11111111110,mehmet@example.com,05329876543,1985-11-30,2024-02-10\n");

        var rows = await ReadAllAsync(file);

        Assert.Equal([2, 3], rows.Select(r => r.RowNumber));
        Assert.Equal("Ayşe, Nur", rows[0].FirstName);
        Assert.Equal("Yılmaz\nKaya", rows[0].LastName);
        Assert.Contains('\n', rows[0].RawLine);
        Assert.Equal("C-2", rows[1].CustomerId);
    }

    [Fact]
    public async Task Row_with_wrong_column_count_is_yielded_with_structural_error_and_reading_continues()
    {
        var file = Utf8($"{Header}\n" +
                        "C-1,Ayşe,Yılmaz\n" +
                        "C-2,Mehmet,Kaya,11111111110,mehmet@example.com,05329876543,1985-11-30,2024-02-10\n" +
                        "C-3,Can,Demir,10000000146,can@example.com,05321112233,1990-01-01,2024-01-01,extra\n");

        var rows = await ReadAllAsync(file);

        Assert.Equal([2, 3, 4], rows.Select(r => r.RowNumber));
        Assert.Equal(RowErrorCodes.COLUMN_COUNT_MISMATCH, rows[0].StructuralErrorCode);
        Assert.Equal("C-1", rows[0].CustomerId);
        Assert.Null(rows[0].NationalId);
        Assert.Equal("C-1,Ayşe,Yılmaz", rows[0].RawLine);
        Assert.Null(rows[1].StructuralErrorCode);
        Assert.Equal(RowErrorCodes.COLUMN_COUNT_MISMATCH, rows[2].StructuralErrorCode);
    }

    // PostgreSQL text columns cannot store U+0000, so the raw line (written to raw_line / raw_data) must not carry it.
    // The fields keep it, so the field rules still see the original value and reject the row.
    [Fact]
    public async Task Nul_character_is_replaced_in_the_raw_line_but_kept_in_the_fields()
    {
        var line = "C-1,Ay\0şe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05";

        var rows = await ReadAllAsync(Utf8($"{Header}\n{line}\n"));

        var row = Assert.Single(rows);
        Assert.Equal(line.Replace('\0', '�'), row.RawLine);
        Assert.Equal("Ay\0şe", row.FirstName);
    }

    [Fact]
    public async Task Raw_line_is_cut_at_4000_characters_without_splitting_a_surrogate_pair()
    {
        // The emoji is two UTF-16 units; its first one sits at index 3999, the last index that fits.
        var line = new string('x', 3999) + "\U0001F600" + ",Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05";

        var rows = await ReadAllAsync(Utf8($"{Header}\n{line}\n"));

        Assert.Equal(new string('x', 3999), Assert.Single(rows).RawLine);
    }

    [Fact]
    public async Task Header_of_exactly_64K_characters_is_accepted_and_one_more_is_rejected()
    {
        var atLimit = Header + "," + new string('x', (64 * 1024) - Header.Length - 1);
        var overLimit = atLimit + "x";

        await _reader.ValidateHeaderAsync(Utf8(atLimit + "\n"), CancellationToken.None);
        var error = await Assert.ThrowsAsync<CsvFormatException>(
            () => _reader.ValidateHeaderAsync(Utf8(overLimit + "\n"), CancellationToken.None));

        Assert.Equal(64 * 1024, atLimit.Length);
        Assert.Equal(ImportFailureCodes.INVALID_HEADER, error.Code);
    }

    [Fact]
    public async Task Skip_through_row_number_resumes_after_checkpoint()
    {
        var file = Utf8(TenRecordFile());

        var rows = await ReadAllAsync(file, skipThroughRowNumber: 6);

        Assert.Equal(5, rows.Count);
        Assert.Equal(7, rows[0].RowNumber);
        Assert.Equal("C-6", rows[0].CustomerId);
        Assert.Equal(11, rows[^1].RowNumber);
    }

    [Fact]
    public async Task Count_equals_number_of_rows_read()
    {
        var text = $"{Header}\r\n" +
                   "\r\n" +
                   "C-1,Ayşe,\"Yılmaz\r\nKaya\",10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05\r\n" +
                   "\r\n" +
                   "\r\n" +
                   "C-2,Mehmet,Kaya,11111111110,mehmet@example.com,05329876543,1985-11-30,2024-02-10\r\n" +
                   "C-3,short\r\n" +
                   "\r\n";

        var rows = await ReadAllAsync(Utf8(text));
        var count = await _reader.CountRecordsAsync(Utf8(text), CancellationToken.None);

        Assert.Equal(3, rows.Count);
        Assert.Equal(rows.Count, count);
        Assert.Equal([2, 3, 4], rows.Select(r => r.RowNumber));
    }

    [Fact]
    public async Task Header_only_file_has_zero_records()
    {
        var count = await _reader.CountRecordsAsync(Utf8($"{Header}\n"), CancellationToken.None);

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Invalid_utf8_in_the_first_chunk_throws_INVALID_ENCODING()
    {
        var bytes = Encoding.UTF8.GetBytes($"{Header}\nC-1,Ay").Concat(new byte[] { 0xFF, 0xFE }).ToArray();

        var onValidate = await Assert.ThrowsAsync<CsvFormatException>(
            () => _reader.ValidateHeaderAsync(new MemoryStream(bytes), CancellationToken.None));
        var onRead = await Assert.ThrowsAsync<CsvFormatException>(() => ReadAllAsync(new MemoryStream(bytes)));

        Assert.Equal(ImportFailureCodes.INVALID_ENCODING, onValidate.Code);
        Assert.Equal(ImportFailureCodes.INVALID_ENCODING, onRead.Code);
        Assert.DoesNotContain("C-1", onRead.Message);
    }

    [Fact]
    public async Task Invalid_utf8_deep_in_the_file_throws_INVALID_ENCODING_while_reading_rows()
    {
        // Far more than one decoder buffer of valid rows, so the bad bytes are met while CsvHelper pulls more text.
        var valid = new StringBuilder(TenRecordFile());
        for (var i = 0; i < 2_000; i++)
        {
            valid.Append("C-9,Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        var bytes = Encoding.UTF8.GetBytes(valid.ToString()).Concat(new byte[] { 0xC3, 0x28 }).ToArray();

        var error = await Assert.ThrowsAsync<CsvFormatException>(() => ReadAllAsync(new MemoryStream(bytes)));

        Assert.Equal(ImportFailureCodes.INVALID_ENCODING, error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n\r\n")]
    public async Task Empty_stream_throws_EMPTY_FILE(string text)
    {
        var onValidate = await Assert.ThrowsAsync<CsvFormatException>(
            () => _reader.ValidateHeaderAsync(Utf8(text), CancellationToken.None));
        var onBomOnly = await Assert.ThrowsAsync<CsvFormatException>(
            () => _reader.ValidateHeaderAsync(Utf8(text, withBom: true), CancellationToken.None));

        Assert.Equal(ImportFailureCodes.EMPTY_FILE, onValidate.Code);
        Assert.Equal(ImportFailureCodes.EMPTY_FILE, onBomOnly.Code);
    }

    [Fact]
    public async Task Unclosed_quote_throws_RECORD_TOO_LARGE_instead_of_buffering_the_rest_of_the_file()
    {
        // The open quote swallows everything after it; ~2.7 MB of rows is well past the 1 MiB record limit.
        var text = new StringBuilder($"{Header}\nC-1,\"unclosed,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05\n");
        for (var i = 0; i < 30_000; i++)
        {
            text.Append("C-9,Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        var onRead = await Assert.ThrowsAsync<CsvFormatException>(() => ReadAllAsync(Utf8(text.ToString())));
        var onCount = await Assert.ThrowsAsync<CsvFormatException>(
            () => _reader.CountRecordsAsync(Utf8(text.ToString()), CancellationToken.None));

        Assert.Equal(ImportFailureCodes.RECORD_TOO_LARGE, onRead.Code);
        Assert.Equal(ImportFailureCodes.RECORD_TOO_LARGE, onCount.Code);
        Assert.DoesNotContain("C-1", onRead.Message);
    }

    [Fact]
    public async Task Header_longer_than_the_cap_without_line_break_throws_INVALID_HEADER()
    {
        var file = Utf8(new string('x', 70 * 1024));

        var error = await Assert.ThrowsAsync<CsvFormatException>(
            () => _reader.ValidateHeaderAsync(file, CancellationToken.None));

        Assert.Equal(ImportFailureCodes.INVALID_HEADER, error.Code);
        Assert.Contains("çok uzun", error.Message); // not the "missing columns" message
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public async Task Every_line_break_style_ends_the_header_and_the_rest_is_parsed(string lineBreak)
    {
        var text = $"{lineBreak}{Header}{lineBreak}{lineBreak}" +
                   $"C-1,Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05{lineBreak}" +
                   $"C-2,Mehmet,Kaya,11111111110,mehmet@example.com,05329876543,1985-11-30,2024-02-10{lineBreak}";

        var rows = await ReadAllAsync(Utf8(text));

        Assert.Equal([2, 3], rows.Select(r => r.RowNumber));
        Assert.Equal("C-1", rows[0].CustomerId);
        Assert.Equal("C-2", rows[1].CustomerId);
    }

    [Fact]
    public async Task Reader_leaves_the_callers_stream_open()
    {
        var file = Utf8($"{Header}\nC-1,Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05\n");

        await ReadAllAsync(file);

        Assert.True(file.CanRead);
    }

    [Fact]
    public async Task Cancelled_token_stops_reading()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _reader.CountRecordsAsync(Utf8(TenRecordFile()), cts.Token));
    }

    private async Task<List<RawCustomerRow>> ReadAllAsync(Stream stream, int skipThroughRowNumber = 0)
    {
        var rows = new List<RawCustomerRow>();
        await foreach (var row in _reader.ReadAsync(stream, skipThroughRowNumber, CancellationToken.None))
        {
            rows.Add(row);
        }

        return rows;
    }

    private static string TenRecordFile()
    {
        var text = new StringBuilder(Header).Append('\n');
        for (var i = 1; i <= 10; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"C-{i},Ayşe,Yılmaz,10000000146,ayse@example.com,05321234567,1990-04-15,2024-01-05\n");
        }

        return text.ToString();
    }

    private static MemoryStream Utf8(string text, bool withBom = false)
    {
        var body = Encoding.UTF8.GetBytes(text);
        return new MemoryStream(withBom ? [0xEF, 0xBB, 0xBF, .. body] : body);
    }
}
