using System.Globalization;

namespace CustomerImport.IntegrationTests.Infrastructure;

/// <summary>Synthetic T.C. kimlik numbers for test data, built with the same checksum rule the validator checks.</summary>
internal static class SyntheticNationalId
{
    /// <summary>A number that passes the checksum rule; seed 1..899,999,999 gives distinct values.</summary>
    public static string From(int seed)
    {
        var digits = (100_000_000 + seed).ToString(CultureInfo.InvariantCulture).Select(c => c - '0').ToList();
        var odd = digits[0] + digits[2] + digits[4] + digits[6] + digits[8];
        var even = digits[1] + digits[3] + digits[5] + digits[7];
        digits.Add((((odd * 7) - even) % 10 + 10) % 10);
        digits.Add(digits.Sum() % 10);
        return string.Concat(digits);
    }
}
