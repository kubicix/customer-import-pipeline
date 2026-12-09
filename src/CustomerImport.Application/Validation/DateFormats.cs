namespace CustomerImport.Application.Validation;

/// <summary>Accepted date spellings, shared by the birth date and created date rules.</summary>
internal static class DateFormats
{
    public static readonly string[] DateOnlyFormats = ["yyyy-MM-dd", "dd.MM.yyyy"];

    // 'K' accepts "Z", "+03:00" or no offset at all.
    public static readonly string[] DateTimeFormats =
        ["yyyy-MM-dd", "dd.MM.yyyy", "yyyy-MM-ddTHH:mm:ssK", "dd.MM.yyyy HH:mm:ss"];
}
