using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation;

/// <summary>The one place that builds the "field is blank" error, so every rule reports it the same way.</summary>
internal static class RequiredFieldError
{
    public static FieldError For(string field) =>
        new(RowErrorCodes.REQUIRED_FIELD_MISSING, field, $"{field} zorunludur.");
}
