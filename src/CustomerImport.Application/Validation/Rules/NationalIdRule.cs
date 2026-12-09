using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation.Rules;

public sealed class NationalIdRule : ICustomerFieldRule
{
    private const string Field = "National ID";

    public void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(row.NationalId))
        {
            errors.Add(RequiredFieldError.For(Field));
            return;
        }

        var nationalId = row.NationalId.Trim();
        if (NationalIdChecksum.IsValid(nationalId))
        {
            draft.NationalId = nationalId;
            return;
        }

        errors.Add(new FieldError(
            RowErrorCodes.NATIONAL_ID_INVALID,
            Field,
            $"{Field} geçerli bir T.C. kimlik numarası değil."));
    }
}
