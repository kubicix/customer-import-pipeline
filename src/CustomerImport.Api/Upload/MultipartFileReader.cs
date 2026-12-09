using CustomerImport.Api.ErrorHandling;
using CustomerImport.Application.Imports;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace CustomerImport.Api.Upload;

/// <summary>A file part of a multipart request: the name the client sent and the part's body, still unread.</summary>
public sealed record MultipartFile(string FileName, Stream Content);

/// <summary>
/// Finds the uploaded file in a multipart/form-data body without buffering it: MultipartReader walks the request
/// stream part by part, and the file part's body is handed out as a stream that reads straight from the network.
/// </summary>
public static class MultipartFileReader
{
    public const string FileFieldName = "file";

    // RFC 2046 allows boundaries of at most 70 characters; a longer one is not a valid multipart body.
    private const int MaxBoundaryLength = 70;

    /// <summary>True when the request is multipart/form-data with a usable boundary.</summary>
    public static bool TryGetBoundary(HttpRequest request, out string boundary)
    {
        boundary = string.Empty;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = HeaderUtilities.RemoveQuotes(contentType.Boundary);
        if (value.Length is 0 or > MaxBoundaryLength)
        {
            return false;
        }

        boundary = value.ToString();
        return true;
    }

    /// <summary>
    /// The first part named "file" that carries a file name, or null when the body has none. Parts before it are
    /// skipped (MultipartReader drains each one before moving on). The returned stream is valid only until the
    /// request ends and must be read before any further part. A malformed body, here or while the returned
    /// stream is read, throws InvalidUploadException (INVALID_MULTIPART).
    /// </summary>
    public static async Task<MultipartFile?> ReadFileAsync(
        HttpRequest request, string boundary, long bodyLengthLimit, CancellationToken ct)
    {
        // The reader's own default limit is 128 MB per part, below the largest allowed file.
        var reader = new MultipartReader(boundary, request.Body) { BodyLengthLimit = bodyLengthLimit };

        // Only the parsing is inside the try; storing the file happens later, in the caller.
        try
        {
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    && disposition.IsFileDisposition()
                    && HeaderUtilities.RemoveQuotes(disposition.Name).Equals(FileFieldName, StringComparison.Ordinal))
                {
                    return new MultipartFile(FileNameOf(disposition), new MultipartBodyStream(section.Body));
                }
            }

            return null;
        }
        catch (Exception ex) when (IsMalformedBody(ex))
        {
            throw MalformedBody(ex);
        }
    }

    /// <summary>
    /// What MultipartReader throws for a broken structure (InvalidDataException) or a body that ends early
    /// (IOException). BadHttpRequestException is an IOException too, but it is Kestrel's verdict (for example 413)
    /// and keeps its own answer.
    /// </summary>
    internal static bool IsMalformedBody(Exception exception) =>
        exception is InvalidDataException or (IOException and not BadHttpRequestException);

    internal static InvalidUploadException MalformedBody(Exception inner) => new(
        ApiErrorCodes.InvalidMultipart,
        "İstek gövdesi geçerli bir multipart/form-data içeriği değil.",
        inner);

    // filename* (RFC 5987, already decoded by the parser) wins over the plain filename. The plain one only has its
    // quotes removed and is not unescaped, so backslashes in it survive for the file name sanitising to see.
    private static string FileNameOf(ContentDispositionHeaderValue disposition) =>
        !StringSegment.IsNullOrEmpty(disposition.FileNameStar)
            ? disposition.FileNameStar.ToString()
            : HeaderUtilities.RemoveQuotes(disposition.FileName).ToString();
}
