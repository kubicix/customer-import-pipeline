using CustomerImport.Application.Imports;
using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Validation;

/// <summary>Either a normalized customer (no errors) or the complete list of problems found in the row.</summary>
public readonly record struct RowValidationResult(ValidCustomer? Customer, IReadOnlyList<FieldError> Errors)
{
    public bool IsValid => Customer is not null;
}
