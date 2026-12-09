using CustomerImport.Domain.Imports;

namespace CustomerImport.Infrastructure.Persistence.Entities;

/// <summary>Persistence-only shape of the import_row_errors table: one rejected CSV row of a job.</summary>
public sealed class ImportRowError
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public int RowNumber { get; set; }
    public RowErrorType ErrorType { get; set; }
    public string[] ErrorCodes { get; set; } = [];
    public string ErrorMessage { get; set; } = string.Empty;
    public string RawData { get; set; } = string.Empty;
}
