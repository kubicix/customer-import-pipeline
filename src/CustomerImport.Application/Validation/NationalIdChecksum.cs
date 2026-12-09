namespace CustomerImport.Application.Validation;

/// <summary>T.C. kimlik no check: 11 digits, first digit not 0, and the 10th and 11th digits are checksums of the rest.</summary>
public static class NationalIdChecksum
{
    private const int Length = 11;

    public static bool IsValid(ReadOnlySpan<char> value)
    {
        if (value.Length != Length || value[0] == '0')
        {
            return false;
        }

        Span<int> digits = stackalloc int[Length];
        for (var i = 0; i < Length; i++)
        {
            if (!char.IsAsciiDigit(value[i]))
            {
                return false;
            }

            digits[i] = value[i] - '0';
        }

        // Positions are 1-based in the official rule: d1 is digits[0].
        var oddSum = digits[0] + digits[2] + digits[4] + digits[6] + digits[8];
        var evenSum = digits[1] + digits[3] + digits[5] + digits[7];
        var tenth = (((oddSum * 7 - evenSum) % 10) + 10) % 10;
        if (digits[9] != tenth)
        {
            return false;
        }

        var firstTenSum = oddSum + evenSum + digits[9];
        return digits[10] == firstTenSum % 10;
    }
}
