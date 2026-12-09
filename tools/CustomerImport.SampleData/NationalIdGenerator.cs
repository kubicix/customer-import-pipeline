using System.Globalization;

namespace CustomerImport.SampleData;

/// <summary>Builds synthetic T.C. kimlik numbers: nine digits plus the two checksum digits of the official rule.</summary>
public static class NationalIdGenerator
{
    public const int BaseCount = 900_000_000;

    public static string Create(Random rng) => FromBase(rng.Next(BaseCount));

    /// <summary>Each base in 0..BaseCount-1 gives a different number; the first digit is never 0.</summary>
    public static string FromBase(int baseNumber)
    {
        var nine = (100_000_000 + baseNumber).ToString(CultureInfo.InvariantCulture);
        var d = nine.Select(c => c - '0').ToArray();

        var oddSum = d[0] + d[2] + d[4] + d[6] + d[8];
        var evenSum = d[1] + d[3] + d[5] + d[7];
        var tenth = (((oddSum * 7 - evenSum) % 10) + 10) % 10;
        var eleventh = (oddSum + evenSum + tenth) % 10;

        return nine + tenth.ToString(CultureInfo.InvariantCulture) + eleventh.ToString(CultureInfo.InvariantCulture);
    }
}
