// Browser-side half of the error report download. The CSV goes from the Api straight to a file on the user's disk
// (fetch -> blob -> a[download]); it never passes through the Blazor circuit.
// The access token is an argument of downloadErrorReport: it is used for one request header and never stored, logged
// or put in a URL.

const EXPORT_PATH = '/api/v1/imports/';
const REVOKE_AFTER_MS = 60000; // the browser has started the save long before this; the delay only spares slow disks

// Fetches `${apiBaseUrl}/api/v1/imports/{jobId}/errors/export?delimiter=...` and saves it as `fileName`.
// Resolves to the HTTP status: 200 when the file was handed to the browser's download, the Api's status for a refusal
// (401 expired token, 404 no such job, ...), or 0 when no usable answer came (network, CORS, aborted body).
export async function downloadErrorReport(apiBaseUrl, token, jobId, delimiter, fileName) {
    const url = apiBaseUrl.replace(/\/+$/, '') + EXPORT_PATH + encodeURIComponent(jobId) +
        '/errors/export?delimiter=' + encodeURIComponent(delimiter);

    let blob;
    try {
        const response = await fetch(url, {
            headers: { 'Authorization': 'Bearer ' + token, 'Accept': 'text/csv' },
            cache: 'no-store',
            credentials: 'omit',
        });
        if (!response.ok) {
            return response.status;
        }
        // The bytes stay untouched: the export starts with a UTF-8 BOM that Excel needs, and text() would drop it.
        blob = await response.blob();
    } catch {
        return 0;
    }

    const objectUrl = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = objectUrl;
    link.download = fileName;
    link.rel = 'noopener';
    link.hidden = true;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(objectUrl), REVOKE_AFTER_MS);
    return 200;
}
