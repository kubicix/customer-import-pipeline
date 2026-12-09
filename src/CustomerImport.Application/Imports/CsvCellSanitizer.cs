using System.Buffers;
using System.Text;

namespace CustomerImport.Application.Imports;

/// <summary>
/// Spreadsheet programs run a cell that starts with = + - @ (or a tab or carriage return) as a formula, and the
/// raw data of an error report comes from an uploaded file. A leading ' makes the cell plain text.
/// </summary>
public static class CsvCellSanitizer
{
    private static readonly SearchValues<char> _formulaTriggers = SearchValues.Create("=+-@\t\r");

    public static string Sanitize(string value) =>
        value.Length > 0 && _formulaTriggers.Contains(value[0])
            ? "'" + value
            : value;

    /// <summary>
    /// The raw line is itself a CSV record, and Excel splits on the separator of its locale (";" in tr-TR, "," in
    /// en-US), not on the one the report uses. So every piece after a "," ";" or line break may become a cell of its
    /// own, and each piece gets the same ' prefix; opening quotes before the trigger are skipped.
    /// </summary>
    public static string SanitizeRawData(string value)
    {
        if (!value.AsSpan().ContainsAny(_formulaTriggers))
        {
            return value;
        }

        var text = new StringBuilder(value.Length + 8);
        var atPieceStart = true;
        foreach (var c in value)
        {
            if (atPieceStart && _formulaTriggers.Contains(c))
            {
                text.Append('\'');
            }

            text.Append(c);
            atPieceStart = c is ',' or ';' or '\r' or '\n' || (atPieceStart && c == '"');
        }

        return text.ToString();
    }
}
