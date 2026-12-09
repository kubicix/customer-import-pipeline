namespace CustomerImport.Web.Services;

/// <summary>
/// Turkish UI texts for the API's error codes (docs/api.md). Chosen by code, never by title: framework errors keep
/// English titles. Unknown code → the body's detail → a generic message.
/// </summary>
public static class ApiErrorMessages
{
    public const string Generic = "İşlem tamamlanamadı. Lütfen tekrar deneyin.";
    public const string Unreachable = "Sunucuya ulaşılamadı. Bağlantınızı kontrol edip tekrar deneyin.";
    public const string SessionExpired = "Oturum süresi doldu. Lütfen yeniden giriş yapın.";
    public const string InvalidCredentials = "Kullanıcı adı veya şifre hatalı.";

    private static readonly Dictionary<string, string> _messages = new(StringComparer.Ordinal)
    {
        ["BAD_REQUEST"] = "İstek okunamadı.",
        ["UNAUTHORIZED"] = SessionExpired,
        ["NOT_FOUND"] = "İstenen kayıt bulunamadı.",
        ["METHOD_NOT_ALLOWED"] = "Bu işlem desteklenmiyor.",
        ["TOO_MANY_REQUESTS"] = "Çok fazla istek gönderildi. Lütfen bir dakika sonra tekrar deneyin.",
        ["INTERNAL_ERROR"] = "Sunucuda beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.",
        ["CREDENTIALS_REQUIRED"] = "Kullanıcı adı ve şifre zorunludur.",
        ["FILE_REQUIRED"] = "Yüklemek için bir CSV dosyası seçin.",
        ["UNSUPPORTED_FILE_TYPE"] = "Yalnızca .csv uzantılı dosyalar yüklenebilir.",
        ["UNSUPPORTED_MEDIA_TYPE"] = "Yükleme isteği geçersiz: içerik türü multipart/form-data olmalı.",
        ["FILE_TOO_LARGE"] = "Dosya 500 MB sınırını aşıyor.",
        ["INVALID_MULTIPART"] = "Yükleme okunamadı ya da yarıda kesildi. Lütfen tekrar deneyin.",
        ["EMPTY_FILE"] = "Dosya boş ya da hiç kayıt içermiyor.",
        ["INVALID_HEADER"] = "Başlık satırında beklenen kolonlardan biri eksik ya da satır çok uzun.",
        ["INVALID_ENCODING"] = "Dosya geçerli bir UTF-8 kodlamasında değil.",
        ["RECORD_TOO_LARGE"] = "Bir kayıt 1 MB sınırını aşıyor; genellikle kapanmamış bir tırnak.",
        ["FILE_MISSING"] = "Yüklenen dosya depoda bulunamadı.",
        ["MAX_ATTEMPTS_EXCEEDED"] = "İş birden fazla denemede tamamlanamadı.",
        ["JOB_NOT_FOUND"] = "İş bulunamadı.",
        ["INVALID_PAGE"] = "Geçersiz sayfa numarası.",
        ["INVALID_PAGE_SIZE"] = "Sayfa boyutu 1 ile 100 arasında olmalı.",
        ["INVALID_STATUS"] = "Bilinmeyen durum filtresi.",
        ["INVALID_ERROR_TYPE"] = "Hata türü Validation ya da Duplicate olmalı.",
        ["INVALID_CURSOR"] = "Geçersiz sayfalama konumu.",
        ["INVALID_LIMIT"] = "Sayfa boyutu 1 ile 500 arasında olmalı.",
        ["INVALID_DELIMITER"] = "Ayraç virgül ya da noktalı virgül olmalı.",
    };

    public static string For(string? code, string? detail)
    {
        if (code is not null && _messages.TryGetValue(code, out var message))
        {
            return message;
        }

        return string.IsNullOrWhiteSpace(detail) ? Generic : detail;
    }
}
