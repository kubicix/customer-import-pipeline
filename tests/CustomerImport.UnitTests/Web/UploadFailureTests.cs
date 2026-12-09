using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class UploadFailureTests
{
    [Fact]
    public void No_answer_means_the_connection_broke()
    {
        var failure = UploadFailure.From(0, null);

        Assert.Equal("Yükleme kesildi: dosya çok büyük olabilir veya bağlantı koptu.", failure.Message);
        Assert.False(failure.SessionExpired);
    }

    [Fact]
    public void Unauthorized_ends_the_session()
    {
        var failure = UploadFailure.From(401, """{"code":"UNAUTHORIZED","title":"Unauthorized"}""");

        Assert.True(failure.SessionExpired);
        Assert.Equal(ApiErrorMessages.SessionExpired, failure.Message);
    }

    [Fact]
    public void Too_many_uploads_gets_the_upload_specific_text_whatever_the_body_says()
    {
        var failure = UploadFailure.From(429, """{"code":"TOO_MANY_REQUESTS","detail":"Retry in 42s"}""");

        Assert.Equal("Çok fazla yükleme denemesi. Bir dakika sonra tekrar deneyin.", failure.Message);
        Assert.False(failure.SessionExpired);
    }

    [Theory]
    [InlineData(400, "FILE_REQUIRED", "Yüklemek için bir CSV dosyası seçin.")]
    [InlineData(400, "UNSUPPORTED_FILE_TYPE", "Yalnızca .csv uzantılı dosyalar yüklenebilir.")]
    [InlineData(400, "EMPTY_FILE", "Dosya boş ya da hiç kayıt içermiyor.")]
    [InlineData(400, "INVALID_HEADER", "Başlık satırında beklenen kolonlardan biri eksik ya da satır çok uzun.")]
    [InlineData(400, "INVALID_ENCODING", "Dosya geçerli bir UTF-8 kodlamasında değil.")]
    [InlineData(400, "INVALID_MULTIPART", "Yükleme okunamadı ya da yarıda kesildi. Lütfen tekrar deneyin.")]
    [InlineData(413, "FILE_TOO_LARGE", "Dosya 500 MB sınırını aşıyor.")]
    [InlineData(415, "UNSUPPORTED_MEDIA_TYPE", "Yükleme isteği geçersiz: içerik türü multipart/form-data olmalı.")]
    public void Upload_codes_map_to_turkish_text_by_code_not_by_title(int status, string code, string expected)
    {
        var body = $$"""{"title":"English framework title","status":{{status}},"detail":"English detail","code":"{{code}}"}""";

        Assert.Equal(expected, UploadFailure.From(status, body).Message);
    }

    [Fact]
    public void Over_the_size_limit_without_a_problem_body_is_still_too_large()
    {
        Assert.Equal("Dosya 500 MB sınırını aşıyor.", UploadFailure.From(413, null).Message);
    }

    [Fact]
    public void Unknown_code_falls_back_to_detail_then_to_a_generic_text()
    {
        Assert.Equal("Bir şey oldu", UploadFailure.From(400, """{"code":"NEW_CODE","detail":"Bir şey oldu"}""").Message);
        Assert.Equal(ApiErrorMessages.Generic, UploadFailure.From(500, """{"code":"NEW_CODE"}""").Message);
    }

    [Theory]
    [InlineData("<html><body>502 Bad Gateway</body></html>")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    [InlineData(null)]
    public void A_body_that_is_not_a_problem_document_gives_the_generic_text(string? body)
    {
        Assert.Equal(ApiErrorMessages.Generic, UploadFailure.From(502, body).Message);
    }

    [Theory]
    [InlineData("RECORD_TOO_LARGE", "Bir kayıt 1 MB sınırını aşıyor; genellikle kapanmamış bir tırnak.")]
    [InlineData("FILE_MISSING", "Yüklenen dosya depoda bulunamadı.")]
    [InlineData("MAX_ATTEMPTS_EXCEEDED", "İş birden fazla denemede tamamlanamadı.")]
    [InlineData("EMPTY_FILE", "Dosya boş ya da hiç kayıt içermiyor.")]
    public void Job_failure_codes_have_turkish_texts(string code, string expected)
    {
        Assert.Equal(expected, ApiErrorMessages.For(code, "ignored detail"));
    }
}
