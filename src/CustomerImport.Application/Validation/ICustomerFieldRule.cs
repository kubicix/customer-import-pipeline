using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation;

/// <summary>
/// Validates and normalizes one field. A rule either fills its slot in the draft or adds errors, never both.
/// New validation = new class + one registration line.
/// </summary>
public interface ICustomerFieldRule
{
    void Apply(RawCustomerRow row, CustomerDraft draft, ICollection<FieldError> errors);
}
