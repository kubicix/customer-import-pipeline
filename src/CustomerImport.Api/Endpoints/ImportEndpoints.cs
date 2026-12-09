using CustomerImport.Api.ErrorHandling;
using CustomerImport.Api.Security;
using CustomerImport.Api.Upload;
using CustomerImport.Application.Imports;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CustomerImport.Api.Endpoints;

public static class ImportEndpoints
{
    public const string Tag = "Imports";

    // Room for the multipart framing (boundaries, part headers) around the file itself.
    private const long MultipartOverheadBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        // Read once here, from the options validated at startup: the limits become endpoint metadata.
        var bodyLimit = BodyLimit(app.ServiceProvider.GetRequiredService<IOptions<ImportOptions>>().Value);

        // Raises the request size limit for this endpoint only; every other endpoint keeps Kestrel's default.
        // A token-less client cannot use this: the fallback policy rejects it before the body is read.
        app.MapPost("/api/v1/imports", UploadAsync)
            .DisableAntiforgery()
            .WithMetadata(
                new RequestSizeLimitAttribute(bodyLimit),
                new RequestFormLimitsAttribute { MultipartBodyLengthLimit = bodyLimit })
            .RequireRateLimiting(RateLimitOptions.UploadPolicy)
            .WithName("UploadImport")
            .WithSummary("Uploads a customer CSV file and queues it for import.")
            .WithTags(Tag)
            .Produces<ImportJobDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        app.MapGet("/api/v1/imports", ListAsync)
            .WithName("ListImports")
            .WithSummary("Lists import jobs, newest first (an Operator sees only their own).")
            .WithTags(Tag)
            .Produces<PagedResult<ImportJobDto>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        app.MapGet("/api/v1/imports/{id:guid}", GetAsync)
            .WithName("GetImport")
            .WithSummary("Returns one import job with its progress counters.")
            .WithTags(Tag)
            .Produces<ImportJobDto>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    /// <summary>Someone else's job and a job that does not exist look the same on purpose.</summary>
    internal static ProblemHttpResult JobNotFound() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "İş bulunamadı.",
            detail: "Bu kimliğe sahip bir içe aktarma işi yok.",
            extensions: new Dictionary<string, object?> { ["code"] = ApiErrorCodes.JobNotFound });

    private static async Task<IResult> ListAsync(
        string? status, string? page, string? pageSize, ImportQueryService imports, CancellationToken ct)
    {
        var pageNumber = QueryParameter.ParseInt(page, QueryErrorCodes.INVALID_PAGE, "Sayfa numarası bir tam sayı olmalıdır.");
        var size = QueryParameter.ParseInt(pageSize, QueryErrorCodes.INVALID_PAGE_SIZE, "Sayfa boyutu bir tam sayı olmalıdır.");
        return TypedResults.Ok(await imports.ListAsync(status, pageNumber, size, ct));
    }

    private static async Task<IResult> GetAsync(Guid id, ImportQueryService imports, CancellationToken ct)
    {
        var job = await imports.GetAuthorizedAsync(id, ct);
        return job is null ? JobNotFound() : TypedResults.Ok(ImportJobDto.From(job));
    }

    // Takes the raw HttpRequest: no form binding, so the body is never buffered in memory or in a temp file.
    // Refusals are exceptions; the global exception handler turns them into ProblemDetails responses.
    private static async Task<IResult> UploadAsync(
        HttpRequest request,
        UploadImportService uploads,
        IOptions<ImportOptions> options,
        CancellationToken ct)
    {
        if (!MultipartFileReader.TryGetBoundary(request, out var boundary))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status415UnsupportedMediaType,
                title: "Desteklenmeyen içerik türü.",
                detail: "Dosya multipart/form-data olarak gönderilmelidir.",
                extensions: new Dictionary<string, object?> { ["code"] = ApiErrorCodes.UnsupportedMediaType });
        }

        var file = await MultipartFileReader.ReadFileAsync(request, boundary, BodyLimit(options.Value), ct)
            ?? throw new InvalidUploadException(
                UploadErrorCodes.FILE_REQUIRED,
                $"İstekte '{MultipartFileReader.FileFieldName}' adlı bir dosya alanı bulunmalıdır.");

        var job = await uploads.UploadAsync(file.FileName, file.Content, ct);
        return TypedResults.Accepted($"/api/v1/imports/{job.Id}", job);
    }

    private static long BodyLimit(ImportOptions options) => options.MaxFileSizeBytes + MultipartOverheadBytes;
}
