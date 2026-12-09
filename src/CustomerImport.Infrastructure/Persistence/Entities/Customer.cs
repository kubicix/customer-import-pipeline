namespace CustomerImport.Infrastructure.Persistence.Entities;

/// <summary>
/// Persistence-only shape of the customers table. Rows are written by the COPY-based batch writer,
/// never through EF; the class exists so the migration and the read side know the table.
/// </summary>
public sealed class Customer
{
    public long Id { get; set; }
    public string CustomerNo { get; set; } = string.Empty;
    public string NationalId { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public DateOnly BirthDate { get; set; }
    public DateTimeOffset RegisteredAt { get; set; }
    public Guid ImportJobId { get; set; }
    public int SourceRowNumber { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
}
