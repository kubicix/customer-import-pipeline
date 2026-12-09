namespace CustomerImport.Infrastructure.Importing;

/// <summary>Picks the field separator from the header line: ';' (Turkish Excel) or ',' (default).</summary>
public static class CsvDelimiterDetector
{
    public static char Detect(string headerLine)
    {
        var commas = 0;
        var semicolons = 0;
        var insideQuotes = false;

        foreach (var c in headerLine)
        {
            if (c == '"')
            {
                insideQuotes = !insideQuotes;
            }
            else if (!insideQuotes && c == ',')
            {
                commas++;
            }
            else if (!insideQuotes && c == ';')
            {
                semicolons++;
            }
        }

        return semicolons > commas ? ';' : ',';
    }
}
