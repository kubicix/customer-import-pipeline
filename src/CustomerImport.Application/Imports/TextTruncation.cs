namespace CustomerImport.Application.Imports;

/// <summary>
/// Cuts text to a maximum number of UTF-16 units. A plain substring can end between the two halves of a
/// surrogate pair (an emoji, for example); the lone half is not valid UTF-16 and Npgsql refuses to encode it.
/// </summary>
public static class TextTruncation
{
    public static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        // The last kept unit is the first half of a pair: drop it too, so the pair goes out whole.
        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..length];
    }
}
