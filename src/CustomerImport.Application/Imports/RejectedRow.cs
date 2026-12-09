using CustomerImport.Domain.Imports;

namespace CustomerImport.Application.Imports;

/// <summary>A row that was refused, either by validation or because it duplicates an existing customer.</summary>
public sealed record RejectedRow(int RowNumber, RowErrorType Type, IReadOnlyList<FieldError> Errors, string RawLine);
