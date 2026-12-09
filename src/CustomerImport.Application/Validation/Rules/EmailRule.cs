using System.Text.RegularExpressions;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation.Rules;

public sealed partial class EmailRule : ICustomerFieldRule
{
    private const string Field = "Email";
    private const int MaxLength = 254;
    private const int MaxLocalPartLength = 64;

    public void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(row.Email))
        {
            errors.Add(RequiredFieldError.For(Field));
            return;
        }

        // Invariant lowercasing: under tr-TR, ToLower() would turn 'I' into the dotless 'ı'.
        var email = row.Email.Trim().ToLowerInvariant();
        if (IsValid(email))
        {
            draft.Email = email;
            return;
        }

        errors.Add(new FieldError(
            RowErrorCodes.EMAIL_INVALID,
            Field,
            $"{Field} geçerli bir e-posta adresi değil (en fazla {MaxLength} karakter, @ öncesi en fazla {MaxLocalPartLength})."));
    }

    private static bool IsValid(string email)
    {
        if (email.Length > MaxLength)
        {
            return false;
        }

        try
        {
            // The pattern has no '@' in the local part, so the first '@' separates local part and domain.
            return EmailPattern().IsMatch(email) && email.IndexOf('@') <= MaxLocalPartLength;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^[a-z0-9._%+-]+@[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EmailPattern();
}
