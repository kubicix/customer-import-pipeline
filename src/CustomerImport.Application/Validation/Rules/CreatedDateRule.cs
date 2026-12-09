using System.Globalization;
using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation.Rules;

public sealed class CreatedDateRule(TimeProvider timeProvider) : ICustomerFieldRule
{
    private const string Field = "Created Date";

    public void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(row.CreatedDate))
        {
            errors.Add(RequiredFieldError.For(Field));
            return;
        }

        // Date-only values become midnight UTC; values without an offset are read as UTC.
        var parsed = DateTimeOffset.TryParseExact(
            row.CreatedDate.Trim(),
            DateFormats.DateTimeFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var createdAt);

        if (parsed && IsInRange(createdAt, draft.BirthDate))
        {
            draft.RegisteredAt = createdAt;
            return;
        }

        errors.Add(new FieldError(
            RowErrorCodes.CREATED_DATE_INVALID,
            Field,
            $"{Field} geçerli bir tarih değil (yyyy-MM-dd, dd.MM.yyyy, yyyy-MM-ddTHH:mm:ss veya dd.MM.yyyy HH:mm:ss; yarından ileri ve doğum tarihinden önce olamaz)."));
    }

    // draft.BirthDate is filled by BirthDateRule, which must be registered before this rule.
    // When it is null (blank or invalid birth date) the "not before birth date" check is skipped.
    private bool IsInRange(DateTimeOffset createdAt, DateOnly? birthDate)
    {
        if (createdAt > timeProvider.GetUtcNow().AddDays(1))
        {
            return false;
        }

        // Compared by UTC calendar date: created on the birth day itself is allowed.
        return birthDate is null || DateOnly.FromDateTime(createdAt.UtcDateTime) >= birthDate;
    }
}
