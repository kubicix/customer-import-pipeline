using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation.Rules;

/// <summary>One rule for both name columns; the two factory methods say which column it reads and which draft slot it fills.</summary>
public sealed class NameRule : ICustomerFieldRule
{
    private const int MaxLength = 100;

    private readonly string _field;
    private readonly Func<RawCustomerRow, string?> _read;
    private readonly Action<CustomerDraft, string> _write;

    private NameRule(string field, Func<RawCustomerRow, string?> read, Action<CustomerDraft, string> write)
    {
        _field = field;
        _read = read;
        _write = write;
    }

    public static NameRule ForFirstName() =>
        new("First Name", row => row.FirstName, (draft, name) => draft.FirstName = name);

    public static NameRule ForLastName() =>
        new("Last Name", row => row.LastName, (draft, name) => draft.LastName = name);

    public void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors)
    {
        var value = _read(row);
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(RequiredFieldError.For(_field));
            return;
        }

        var name = value.Trim();
        if (name.Length <= MaxLength && name.All(IsAllowed))
        {
            _write(draft, name);
            return;
        }

        errors.Add(new FieldError(
            RowErrorCodes.NAME_INVALID,
            _field,
            $"{_field} yalnızca harf, boşluk, ', - ve . içerebilir ve en fazla {MaxLength} karakter olmalıdır."));
    }

    // char.IsLetter covers the Unicode letter categories (\p{L}), so Turkish letters like ş, ğ, İ pass.
    private static bool IsAllowed(char c) => char.IsLetter(c) || c is ' ' or '\'' or '-' or '.';
}
