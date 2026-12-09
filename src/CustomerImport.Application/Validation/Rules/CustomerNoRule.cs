using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation.Rules;

public sealed class CustomerNoRule : ICustomerFieldRule
{
    private const string Field = "Customer ID";
    private const int MaxLength = 50;

    public void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(row.CustomerId))
        {
            errors.Add(RequiredFieldError.For(Field));
            return;
        }

        var customerNo = row.CustomerId.Trim();
        if (customerNo.Length <= MaxLength && customerNo.All(IsAllowed))
        {
            draft.CustomerNo = customerNo;
            return;
        }

        errors.Add(new FieldError(
            RowErrorCodes.CUSTOMER_ID_INVALID,
            Field,
            $"{Field} yalnızca harf, rakam, '_' ve '-' içerebilir ve en fazla {MaxLength} karakter olmalıdır."));
    }

    private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';
}
