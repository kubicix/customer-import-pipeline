using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CustomerImport.Web.Contracts;

namespace CustomerImport.Web.Services;

/// <summary>
/// Typed client for the Api (server → Api over Api:InternalBaseUrl). Every call but login carries the session's
/// Bearer token; a 401 signs the session out as expired. Failures surface as <see cref="ApiException"/> whose message
/// is the Turkish text to show. Bodies are never logged.
/// </summary>
public sealed class ImportApiClient(HttpClient http, AuthSession session)
{
    private const string ImportsPath = "api/v1/imports";

    /// <summary>Null when the API rejects the credentials (401); other failures throw.</summary>
    public async Task<LoginResponse?> LoginAsync(string userName, string password, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(userName, password)),
        };
        using var response = await SendAsync(request, ct);

        // A wrong password is not an expired session: the session is left alone.
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }

        return await ReadAsync<LoginResponse>(response, ct);
    }

    public Task<PagedResult<ImportJobDto>> ListAsync(string? status, int page, int pageSize, CancellationToken ct)
    {
        var statusQuery = string.IsNullOrEmpty(status) ? "" : "status=" + Uri.EscapeDataString(status) + "&";
        var uri = string.Create(
            CultureInfo.InvariantCulture, $"{ImportsPath}?{statusQuery}page={page}&pageSize={pageSize}");
        return GetAsync<PagedResult<ImportJobDto>>(uri, ct);
    }

    /// <summary>Null when the job does not exist or belongs to another user (both are 404 JOB_NOT_FOUND).</summary>
    public Task<ImportJobDto?> GetAsync(Guid id, CancellationToken ct) =>
        GetOrNullAsync<ImportJobDto>(JobPath(id), ct);

    /// <summary>Null when the job does not exist or belongs to another user.</summary>
    public Task<ImportSummaryDto?> GetSummaryAsync(Guid id, CancellationToken ct) =>
        GetOrNullAsync<ImportSummaryDto>(JobPath(id) + "/summary", ct);

    /// <summary>One page of rejected rows; pass the previous page's NextCursor (null for the first page).</summary>
    public Task<ErrorPage> ListErrorsAsync(Guid id, string? type, int? cursor, int limit, CancellationToken ct)
    {
        var typeQuery = string.IsNullOrEmpty(type) ? "" : "type=" + Uri.EscapeDataString(type) + "&";
        var cursorQuery = cursor is null ? "" : string.Create(CultureInfo.InvariantCulture, $"cursor={cursor}&");
        var uri = string.Create(
            CultureInfo.InvariantCulture, $"{JobPath(id)}/errors?{typeQuery}{cursorQuery}limit={limit}");
        return GetAsync<ErrorPage>(uri, ct);
    }

    private static string JobPath(Guid id) => ImportsPath + "/" + id.ToString("D", CultureInfo.InvariantCulture);

    private async Task<T> GetAsync<T>(string uri, CancellationToken ct)
    {
        using var response = await SendAuthorizedGetAsync(uri, ct);
        return await ReadAsync<T>(response, ct);
    }

    private async Task<T?> GetOrNullAsync<T>(string uri, CancellationToken ct)
        where T : class
    {
        using var response = await SendAuthorizedGetAsync(uri, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        return await ReadAsync<T>(response, ct);
    }

    private async Task<HttpResponseMessage> SendAuthorizedGetAsync(string uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (session.AccessToken is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var response = await SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            await session.SignOutAsync(expired: true);
            throw new ApiException(HttpStatusCode.Unauthorized, "UNAUTHORIZED", ApiErrorMessages.SessionExpired);
        }

        return response;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException(null, null, ApiErrorMessages.Unreachable, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // HttpClient's own timeout, not the caller cancelling.
            throw new ApiException(null, null, ApiErrorMessages.Unreachable, ex);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadProblemAsync(response, ct);
            throw new ApiException(
                response.StatusCode, problem?.Code, ApiErrorMessages.For(problem?.Code, problem?.Detail));
        }

        return await response.Content.ReadFromJsonAsync<T>(ct)
            ?? throw new ApiException(response.StatusCode, null, ApiErrorMessages.Generic);
    }

    private static async Task<ProblemBody?> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ProblemBody>(ct);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            // Not JSON at all (e.g. a proxy's HTML error page).
            return null;
        }
    }
}
