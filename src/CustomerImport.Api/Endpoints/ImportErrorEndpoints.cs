using CustomerImport.Application.Imports;

namespace CustomerImport.Api.Endpoints;

/// <summary>Summary, error listing and error export of one import. Each route checks the job's owner first.</summary>
public static class ImportErrorEndpoints
{
    public static IEndpointRouteBuilder MapImportErrorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/imports/{id:guid}/summary", GetSummaryAsync)
            .WithName("GetImportSummary")
            .WithSummary("Returns the result of an import in numbers, with a count per error code.")
            .WithTags(ImportEndpoints.Tag)
            .Produces<ImportSummaryDto>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/v1/imports/{id:guid}/errors", ListErrorsAsync)
            .WithName("ListImportErrors")
            .WithSummary("Lists the rejected rows of an import, one page at a time (cursor = last row number).")
            .WithTags(ImportEndpoints.Tag)
            .Produces<ErrorPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/v1/imports/{id:guid}/errors/export", ExportAsync)
            .WithName("ExportImportErrors")
            .WithSummary("Downloads every rejected row of an import as a CSV file (delimiter=comma|semicolon).")
            .WithTags(ImportEndpoints.Tag)
            .Produces(StatusCodes.Status200OK, contentType: "text/csv")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> GetSummaryAsync(Guid id, ImportQueryService imports, CancellationToken ct)
    {
        var job = await imports.GetAuthorizedAsync(id, ct);
        return job is null ? ImportEndpoints.JobNotFound() : TypedResults.Ok(await imports.GetSummaryAsync(job, ct));
    }

    private static async Task<IResult> ListErrorsAsync(
        Guid id, string? type, string? cursor, string? limit, ImportQueryService imports, CancellationToken ct)
    {
        var job = await imports.GetAuthorizedAsync(id, ct);
        if (job is null)
        {
            return ImportEndpoints.JobNotFound();
        }

        var afterRowNumber = QueryParameter.ParseInt(cursor, QueryErrorCodes.INVALID_CURSOR, "İmleç bir tam sayı olmalıdır.");
        var pageSize = QueryParameter.ParseInt(limit, QueryErrorCodes.INVALID_LIMIT, "Limit bir tam sayı olmalıdır.");
        return TypedResults.Ok(await imports.ListErrorsAsync(job, type, afterRowNumber, pageSize, ct));
    }

    // The job is checked before the first byte is written: after that the status line can no longer change.
    // The CSV goes straight into the response body, row by row; nothing here holds the report in memory.
    private static async Task<IResult> ExportAsync(
        Guid id,
        string? delimiter,
        ImportQueryService imports,
        ErrorReportService report,
        HttpResponse response,
        CancellationToken ct)
    {
        var job = await imports.GetAuthorizedAsync(id, ct);
        if (job is null)
        {
            return ImportEndpoints.JobNotFound();
        }

        var separator = ErrorReportService.ParseDelimiter(delimiter);
        response.ContentType = "text/csv; charset=utf-8";
        response.Headers.ContentDisposition = $"attachment; filename=\"{job.JobNumber}-errors.csv\"";
        await report.WriteCsvAsync(job, separator, response.Body, ct);
        return TypedResults.Empty;
    }
}
