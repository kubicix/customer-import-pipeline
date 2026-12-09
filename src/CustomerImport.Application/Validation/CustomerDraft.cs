namespace CustomerImport.Application.Validation;

/// <summary>Normalized values collected by the rules. A slot stays null when its rule found an error.</summary>
public sealed class CustomerDraft
{
    public string? CustomerNo { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? NationalId { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public DateOnly? BirthDate { get; set; }
    public DateTimeOffset? RegisteredAt { get; set; }
}
