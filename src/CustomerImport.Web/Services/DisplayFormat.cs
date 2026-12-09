using System.Globalization;

namespace CustomerImport.Web.Services;

/// <summary>Turkish number and size formatting for the page. Never used for anything sent to the Api.</summary>
public static class DisplayFormat
{
    public const string None = "—";

    private static readonly CultureInfo _turkish = ResolveTurkish();

    public static string Count(long value) => value.ToString("N0", _turkish);

    public static string Count(long? value) => value is { } v ? Count(v) : None;

    /// <summary>"%45,3": Turkish puts the percent sign first and uses a decimal comma.</summary>
    public static string Percent(decimal value) => "%" + value.ToString("0.#", _turkish);

    /// <summary>"0,41 sn", "12,3 sn", "2 dk 5 sn", "1 sa 2 dk": the largest unit that fits; a dash when unknown.</summary>
    public static string Duration(double? seconds)
    {
        if (seconds is not { } value || double.IsNaN(value) || value < 0)
        {
            return None;
        }

        if (value < 10)
        {
            return value.ToString("0.##", _turkish) + " sn";
        }

        if (Math.Round(value, 1) < 60)
        {
            return value.ToString("0.#", _turkish) + " sn";
        }

        var total = (long)Math.Round(value);
        var (hours, minutes, rest) = (total / 3600, total % 3600 / 60, total % 60);
        return hours > 0
            ? $"{hours.ToString("N0", _turkish)} sa {minutes} dk"
            : $"{minutes} dk {rest} sn";
    }

    /// <summary>"24.249 satır/sn"; whole rows, a dash when unknown.</summary>
    public static string Rate(double? rowsPerSecond) =>
        rowsPerSecond is { } value && double.IsFinite(value) && value >= 0
            ? Math.Round(value).ToString("N0", _turkish) + " satır/sn"
            : None;

    /// <summary>Binary units under the same names the 500 MB limit uses.</summary>
    public static string FileSize(long bytes)
    {
        const double Step = 1024;
        if (bytes < Step)
        {
            return bytes.ToString("N0", _turkish) + " B";
        }

        var value = bytes / Step;
        var unit = "KB";
        foreach (var next in new[] { "MB", "GB" })
        {
            if (value < Step)
            {
                break;
            }

            value /= Step;
            unit = next;
        }

        return value.ToString("0.#", _turkish) + " " + unit;
    }

    private static CultureInfo ResolveTurkish()
    {
        try
        {
            return CultureInfo.GetCultureInfo("tr-TR");
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}
