namespace CustomerImport.Domain.Imports;

/// <summary>Error codes stored with each rejected row. The value always equals the name.</summary>
public static class RowErrorCodes
{
    public const string REQUIRED_FIELD_MISSING = "REQUIRED_FIELD_MISSING";
    public const string COLUMN_COUNT_MISMATCH = "COLUMN_COUNT_MISMATCH";
    public const string CUSTOMER_ID_INVALID = "CUSTOMER_ID_INVALID";
    public const string NAME_INVALID = "NAME_INVALID";
    public const string NATIONAL_ID_INVALID = "NATIONAL_ID_INVALID";
    public const string EMAIL_INVALID = "EMAIL_INVALID";
    public const string PHONE_INVALID = "PHONE_INVALID";
    public const string BIRTH_DATE_INVALID = "BIRTH_DATE_INVALID";
    public const string CREATED_DATE_INVALID = "CREATED_DATE_INVALID";
    public const string DUPLICATE_CUSTOMER_ID = "DUPLICATE_CUSTOMER_ID";
    public const string DUPLICATE_NATIONAL_ID = "DUPLICATE_NATIONAL_ID";
}
