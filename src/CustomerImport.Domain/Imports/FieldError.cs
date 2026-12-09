namespace CustomerImport.Domain.Imports;

/// <summary>One problem found in one field of a CSV row. Message is Turkish, Code is a stable English constant.</summary>
public sealed record FieldError(string Code, string Field, string Message);
