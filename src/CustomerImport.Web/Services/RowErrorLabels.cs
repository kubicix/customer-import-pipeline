using MudBlazor;

namespace CustomerImport.Web.Services;

/// <summary>
/// Turkish names for the row error codes and types of docs/api.md ("Satır hata kodları"), kept in this one place.
/// A code the UI does not know yet shows as the code itself, so a newer backend never renders an empty bar.
/// </summary>
public static class RowErrorLabels
{
    public const string Validation = "Validation";
    public const string Duplicate = "Duplicate";

    private static readonly Dictionary<string, (string Label, string Description)> _codes = new(StringComparer.Ordinal)
    {
        ["REQUIRED_FIELD_MISSING"] = ("Zorunlu alan boş", "Alan boş ya da yalnızca boşluk."),
        ["COLUMN_COUNT_MISMATCH"] = ("Sütun sayısı uyuşmuyor", "Satırdaki sütun sayısı başlık satırıyla aynı değil."),
        ["CUSTOMER_ID_INVALID"] = ("Geçersiz Customer ID", "Yalnızca harf, rakam, _ ve - içerebilir; en fazla 50 karakter."),
        ["NAME_INVALID"] = ("Geçersiz ad ya da soyad", "Yalnızca harf, boşluk, ', - ve . içerebilir; en fazla 100 karakter."),
        ["NATIONAL_ID_INVALID"] = ("Geçersiz T.C. kimlik no", "11 hane olmalı, ilk hane 0 olmamalı ve kontrol basamakları tutmalı."),
        ["EMAIL_INVALID"] = ("Geçersiz e-posta", "Geçerli bir e-posta adresi değil."),
        ["PHONE_INVALID"] = ("Geçersiz cep telefonu", "Geçerli bir Türkiye cep telefonu değil."),
        ["BIRTH_DATE_INVALID"] = ("Geçersiz doğum tarihi", "yyyy-MM-dd ya da dd.MM.yyyy olmalı; 1900-01-01 ile bugün arasında kalmalı."),
        ["CREATED_DATE_INVALID"] = ("Geçersiz oluşturulma tarihi", "Desteklenen bir tarih biçiminde olmalı; yarından ileri ya da doğum tarihinden önce olamaz."),
        ["DUPLICATE_CUSTOMER_ID"] = ("Mükerrer Customer ID", "Customer ID daha önce kaydedilmiş bir müşteriye ait."),
        ["DUPLICATE_NATIONAL_ID"] = ("Mükerrer T.C. kimlik no", "T.C. kimlik no daha önce kaydedilmiş bir müşteriye ait."),
    };

    public static string Label(string code) => _codes.TryGetValue(code, out var info) ? info.Label : code;

    /// <summary>The longer explanation, or null for a code the UI has no text for.</summary>
    public static string? Description(string code) => _codes.TryGetValue(code, out var info) ? info.Description : null;

    public static string TypeLabel(string type) => type switch
    {
        Validation => "Doğrulama",
        Duplicate => "Mükerrer",
        _ => type,
    };

    public static string TypeIcon(string type) => type switch
    {
        Validation => Icons.Material.Outlined.ErrorOutline,
        Duplicate => Icons.Material.Outlined.ContentCopy,
        _ => Icons.Material.Outlined.HelpOutline,
    };

    /// <summary>Lower-case CSS modifier (type-validation, type-duplicate); unknown types share "unknown".</summary>
    public static string TypeKey(string type) => type switch
    {
        Validation => "validation",
        Duplicate => "duplicate",
        _ => "unknown",
    };
}
