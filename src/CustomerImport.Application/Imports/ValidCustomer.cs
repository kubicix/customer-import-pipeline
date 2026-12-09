namespace CustomerImport.Application.Imports;

/// <summary>A row that passed validation, with every field already normalized (trimmed, lowercased e-mail, +90 phone, UTC time).</summary>
public sealed record ValidCustomer(
    int RowNumber,
    string CustomerNo,
    string FirstName,
    string LastName,
    string NationalId,
    string Email,
    string Phone,
    DateOnly BirthDate,
    DateTimeOffset RegisteredAt,
    string RawLine);
