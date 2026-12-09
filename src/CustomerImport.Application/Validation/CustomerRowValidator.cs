using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation;

/// <summary>Runs every field rule on a row and reports all problems at once, not just the first.</summary>
public sealed class CustomerRowValidator(IEnumerable<ICustomerFieldRule> rules)
{
    private readonly ICustomerFieldRule[] _rules = rules.ToArray();

    public RowValidationResult Validate(RawCustomerRow row)
    {
        if (row.StructuralErrorCode is not null)
        {
            // The reader only reports structural errors for a wrong column count, so one message covers it.
            var structural = new FieldError(
                row.StructuralErrorCode,
                "Row",
                "Satırdaki sütun sayısı başlık satırıyla uyuşmuyor.");
            return new RowValidationResult(null, [structural]);
        }

        var draft = new CustomerDraft();
        var errors = new List<FieldError>();
        foreach (var rule in _rules)
        {
            rule.Apply(row, draft, errors);
        }

        return errors.Count > 0
            ? new RowValidationResult(null, errors)
            : new RowValidationResult(ToCustomer(row, draft), []);
    }

    // No errors means every rule filled its slot, so the nullable slots are all set.
    private static ValidCustomer ToCustomer(RawCustomerRow row, CustomerDraft draft) =>
        new(
            row.RowNumber,
            draft.CustomerNo!,
            draft.FirstName!,
            draft.LastName!,
            draft.NationalId!,
            draft.Email!,
            draft.Phone!,
            draft.BirthDate!.Value,
            draft.RegisteredAt!.Value,
            row.RawLine);
}
