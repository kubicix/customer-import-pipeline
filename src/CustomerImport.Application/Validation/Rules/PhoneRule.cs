using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation.Rules;

/// <summary>Accepts Turkish mobile numbers only (5xx xxx xx xx) and stores them as +905XXXXXXXXX.</summary>
public sealed class PhoneRule : ICustomerFieldRule
{
    private const string Field = "Phone";
    private const string CountryPrefix = "+90";
    private const int NationalNumberLength = 10;

    public void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(row.Phone))
        {
            errors.Add(RequiredFieldError.For(Field));
            return;
        }

        var nationalNumber = ToNationalNumber(row.Phone);
        if (nationalNumber.Length == NationalNumberLength
            && nationalNumber[0] == '5'
            && nationalNumber.All(char.IsAsciiDigit))
        {
            draft.Phone = CountryPrefix + nationalNumber;
            return;
        }

        errors.Add(new FieldError(
            RowErrorCodes.PHONE_INVALID,
            Field,
            $"{Field} geçerli bir Türkiye cep telefonu numarası değil (örnek: 0532 123 45 67)."));
    }

    // "+90 532 123 45 67" and "0532-123-45-67" both become "5321234567".
    private static string ToNationalNumber(string phone)
    {
        var cleaned = string.Concat(phone.Where(c => c is not (' ' or '-' or '(' or ')')));
        if (cleaned.StartsWith(CountryPrefix, StringComparison.Ordinal))
        {
            return cleaned[CountryPrefix.Length..];
        }

        return cleaned.StartsWith('0') ? cleaned[1..] : cleaned;
    }
}
