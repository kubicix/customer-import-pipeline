namespace CustomerImport.Application.Imports;

/// <summary>One CSV record exactly as read: every field is still text. RowNumber: header = 1, first data record = 2.</summary>
/// <remarks>StructuralErrorCode is set by the reader when the record cannot be split into fields (e.g. wrong column count).</remarks>
public sealed record RawCustomerRow(
    int RowNumber,
    string? CustomerId,
    string? FirstName,
    string? LastName,
    string? NationalId,
    string? Email,
    string? Phone,
    string? BirthDate,
    string? CreatedDate,
    string RawLine,
    string? StructuralErrorCode = null);
