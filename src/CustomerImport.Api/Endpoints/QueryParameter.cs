using System.Globalization;
using CustomerImport.Application.Imports;

namespace CustomerImport.Api.Endpoints;

/// <summary>
/// Numeric query parameters arrive as text, so "?page=abc" reaches our code instead of the framework's code-less 400.
/// An empty value ("?page=") means "not given", like a missing one.
/// </summary>
internal static class QueryParameter
{
    public static int? ParseInt(string? value, string errorCode, string message)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new InvalidQueryException(errorCode, message);
    }
}
