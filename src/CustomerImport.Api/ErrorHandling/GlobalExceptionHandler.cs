using CustomerImport.Application.Imports;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CustomerImport.Api.ErrorHandling;

/// <summary>
/// The one place that turns an exception into a response: a ProblemDetails body with a machine-readable "code".
/// Known exceptions become 400/413; anything else becomes a 500 whose body says nothing about the cause, while the
/// full exception goes to the log only.
/// </summary>
public sealed partial class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    IOptions<ImportOptions> importOptions,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    // A client that disconnects (OperationCanceledException while RequestAborted is cancelled) never gets here: the
    // framework's exception handler middleware answers it itself (status 499, no body, debug log, no error).
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = ToProblem(exception);
        if (problem.Status == StatusCodes.Status500InternalServerError)
        {
            LogUnhandledException(exception, httpContext.Request.Method, httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        return await problemDetailsService.TryWriteAsync(
            new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem });
    }

    private ProblemDetails ToProblem(Exception exception) => exception switch
    {
        InvalidUploadException e => Problem(StatusCodes.Status400BadRequest, "Dosya yüklenemedi.", e.Message, e.Code),
        InvalidQueryException e => Problem(StatusCodes.Status400BadRequest, "Geçersiz sorgu parametresi.", e.Message, e.Code),
        FileTooLargeException e => FileTooLarge(e.MaxBytes),

        // Kestrel's request size limit was hit before the storage limit.
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => FileTooLarge(importOptions.Value.MaxFileSizeBytes),
        BadHttpRequestException e => Problem(e.StatusCode, "Geçersiz istek.", "İstek okunamadı.", ApiErrorCodes.BadRequest),

        _ => Problem(
            StatusCodes.Status500InternalServerError,
            "Sunucu hatası.",
            "Beklenmeyen bir hata oluştu.",
            ApiErrorCodes.InternalError),
    };

    private static ProblemDetails FileTooLarge(long maxBytes) => Problem(
        StatusCodes.Status413PayloadTooLarge,
        "Dosya yüklenemedi.",
        $"Dosya en fazla {maxBytes} bayt olabilir.",
        UploadErrorCodes.FILE_TOO_LARGE);

    private static ProblemDetails Problem(int status, string title, string detail, string code) => new()
    {
        Status = status,
        Title = title,
        Detail = detail,
        Extensions = { ["code"] = code },
    };

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception while processing {Method} {Path}")]
    private partial void LogUnhandledException(Exception exception, string method, PathString path);
}
