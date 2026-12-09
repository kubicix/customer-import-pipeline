using System.Globalization;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation.Rules;

public sealed class BirthDateRule(TimeProvider timeProvider) : ICustomerFieldRule
{
    private const string Field = "Birth Date";
    private static readonly DateOnly _earliest = new(1900, 1, 1);

    public void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(row.BirthDate))
        {
            errors.Add(RequiredFieldError.For(Field));
            return;
        }

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var parsed = DateOnly.TryParseExact(
            row.BirthDate.Trim(),
            DateFormats.DateOnlyFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var birthDate);

        if (parsed && birthDate >= _earliest && birthDate <= today)
        {
            draft.BirthDate = birthDate;
            return;
        }

        errors.Add(new FieldError(
            RowErrorCodes.BIRTH_DATE_INVALID,
            Field,
            $"{Field} geçerli bir tarih değil (yyyy-MM-dd veya dd.MM.yyyy; 1900-01-01 ile bugün arasında olmalı)."));
    }
}
