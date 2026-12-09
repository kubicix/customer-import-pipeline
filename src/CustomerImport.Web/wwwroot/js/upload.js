// Browser-side half of the CSV upload. The file goes from here straight to the Api (XMLHttpRequest + FormData); it never
// passes through the Blazor circuit, which only receives progress numbers and the final outcome through dotNetRef.
// The access token is an argument of uploadFile: it is used for one request header and never stored, logged or put in a URL.

const MAX_BYTES = 524288000; // 500 MB, the same limit the Api enforces; checked here for a faster answer only.
const UPLOAD_PATH = '/api/v1/imports';

let busy = false;
let activeRequest = null;
let detachHandlers = null;
let bodySent = false;

function notify(dotNetRef, method, ...args) {
    // The component may already be gone (navigation, circuit end); a failed callback is not an error here.
    try {
        const pending = dotNetRef.invokeMethodAsync(method, ...args);
        if (pending && typeof pending.catch === 'function') {
            pending.catch(() => { });
        }
    } catch {
        // ignored on purpose
    }
}

function problemWith(file) {
    if (!file.name.toLowerCase().endsWith('.csv')) {
        return 'Yalnızca .csv uzantılı dosyalar yüklenebilir.';
    }
    if (file.size > MAX_BYTES) {
        return 'Dosya 500 MB sınırını aşıyor.';
    }
    return null;
}

function carriesFiles(event) {
    const types = event.dataTransfer && event.dataTransfer.types;
    return !!types && Array.prototype.includes.call(types, 'Files');
}

// Wires drag and drop, click, Enter/Space and the file input of the drop zone. All gestures stay in the browser so the
// picker opens within the user's click; .NET hears about a chosen file only after it passed the client-side checks.
export function attachDropZone(zone, input, dotNetRef) {
    detachDropZone();

    const choose = (files) => {
        if (busy || !files || files.length === 0) {
            return;
        }
        if (files.length > 1) {
            input.value = '';
            notify(dotNetRef, 'OnFileRejected', 'Aynı anda yalnızca bir dosya yüklenebilir.');
            return;
        }
        const problem = problemWith(files[0]);
        if (problem) {
            input.value = '';
            notify(dotNetRef, 'OnFileRejected', problem);
            return;
        }
        busy = true;
        notify(dotNetRef, 'OnFileSelected', files[0].name);
    };

    const onDragOver = (event) => {
        if (!carriesFiles(event)) {
            return;
        }
        event.preventDefault();
        event.dataTransfer.dropEffect = busy ? 'none' : 'copy';
        if (!busy) {
            zone.setAttribute('data-dragover', '');
        }
    };
    const onDragLeave = (event) => {
        if (!event.relatedTarget || !zone.contains(event.relatedTarget)) {
            zone.removeAttribute('data-dragover');
        }
    };
    const onDrop = (event) => {
        if (!carriesFiles(event)) {
            return;
        }
        event.preventDefault();
        zone.removeAttribute('data-dragover');
        if (busy) {
            return;
        }
        const files = event.dataTransfer.files;
        if (files.length === 1) {
            // uploadFile reads the file from the input, so the dropped file is handed to it here.
            input.files = files;
        }
        choose(files);
    };
    const onClick = (event) => {
        if (!busy && !event.target.closest('[data-upload-ignore]')) {
            input.click();
        }
    };
    const onKeyDown = (event) => {
        if (!busy && event.target === zone && (event.key === 'Enter' || event.key === ' ')) {
            event.preventDefault();
            input.click();
        }
    };
    const onInputChange = () => choose(input.files);

    // A file dropped beside the zone would make the browser open it and leave the app.
    const onWindowDragOver = (event) => {
        if (carriesFiles(event)) {
            event.preventDefault();
            if (!zone.contains(event.target)) {
                event.dataTransfer.dropEffect = 'none';
            }
        }
    };
    const onWindowDrop = (event) => {
        if (carriesFiles(event)) {
            event.preventDefault();
        }
    };

    zone.addEventListener('dragenter', onDragOver);
    zone.addEventListener('dragover', onDragOver);
    zone.addEventListener('dragleave', onDragLeave);
    zone.addEventListener('drop', onDrop);
    zone.addEventListener('click', onClick);
    zone.addEventListener('keydown', onKeyDown);
    input.addEventListener('change', onInputChange);
    window.addEventListener('dragover', onWindowDragOver);
    window.addEventListener('drop', onWindowDrop);

    detachHandlers = () => {
        zone.removeEventListener('dragenter', onDragOver);
        zone.removeEventListener('dragover', onDragOver);
        zone.removeEventListener('dragleave', onDragLeave);
        zone.removeEventListener('drop', onDrop);
        zone.removeEventListener('click', onClick);
        zone.removeEventListener('keydown', onKeyDown);
        input.removeEventListener('change', onInputChange);
        window.removeEventListener('dragover', onWindowDragOver);
        window.removeEventListener('drop', onWindowDrop);
        zone.removeAttribute('data-dragover');
    };
}

// Stops listening and drops an upload still in flight (the page was left).
export function detachDropZone() {
    if (activeRequest) {
        activeRequest.onload = activeRequest.onerror = activeRequest.ontimeout = activeRequest.onabort = null;
        activeRequest.upload.onprogress = activeRequest.upload.onload = null;
        activeRequest.abort();
        activeRequest = null;
    }
    if (detachHandlers) {
        detachHandlers();
        detachHandlers = null;
    }
    busy = false;
}

// Lets the zone accept a new file after .NET declined to start the upload it was told about.
export function resetUpload(inputElement) {
    busy = false;
    if (inputElement) {
        inputElement.value = '';
    }
}

export function cancelUpload() {
    // Once the last byte is out the Api may already have committed the job, so a late click (queued before the
    // button went away) must not abort and report "cancelled".
    if (activeRequest && !bodySent) {
        activeRequest.abort();
    }
}

// POSTs the file held by inputElement to `${apiBaseUrl}/api/v1/imports`. Outcomes go to dotNetRef:
//   OnUploadProgress(percent) when the whole-number percentage changes,
//   OnUploadCompleted(responseText) for a 2xx answer (202 with the job),
//   OnUploadFailed(status, responseText) for any other answer, or (0, null) when no answer came (connection reset),
//   OnUploadCancelled() after cancelUpload.
export function uploadFile(apiBaseUrl, token, inputElement, dotNetRef) {
    const file = inputElement.files && inputElement.files[0];
    if (!file) {
        busy = false;
        notify(dotNetRef, 'OnFileRejected', 'Yüklemek için bir CSV dosyası seçin.');
        return;
    }
    const problem = problemWith(file);
    if (problem) {
        busy = false;
        inputElement.value = '';
        notify(dotNetRef, 'OnFileRejected', problem);
        return;
    }

    busy = true;
    bodySent = false;
    const body = new FormData();
    body.append('file', file, file.name);

    const request = new XMLHttpRequest();
    activeRequest = request;
    let lastPercent = -1;
    const finish = () => {
        busy = false;
        if (activeRequest === request) {
            activeRequest = null;
        }
        inputElement.value = ''; // so choosing the same file again still raises a change event
    };
    const reportPercent = (percent) => {
        if (percent !== lastPercent) {
            lastPercent = percent;
            notify(dotNetRef, 'OnUploadProgress', percent);
        }
    };

    request.open('POST', apiBaseUrl.replace(/\/+$/, '') + UPLOAD_PATH);
    request.setRequestHeader('Authorization', 'Bearer ' + token);
    request.setRequestHeader('Accept', 'application/json');
    request.upload.onprogress = (event) => {
        if (event.lengthComputable && event.total > 0) {
            reportPercent(Math.min(99, Math.floor((event.loaded * 100) / event.total)));
        }
    };
    request.upload.onload = () => {
        bodySent = true;
        reportPercent(100);
    };
    request.onload = () => {
        finish();
        if (request.status >= 200 && request.status < 300) {
            notify(dotNetRef, 'OnUploadCompleted', request.responseText);
        } else {
            notify(dotNetRef, 'OnUploadFailed', request.status, request.status === 0 ? null : request.responseText);
        }
    };
    request.onerror = request.ontimeout = () => {
        finish();
        notify(dotNetRef, 'OnUploadFailed', 0, null);
    };
    request.onabort = () => {
        finish();
        notify(dotNetRef, 'OnUploadCancelled');
    };
    request.send(body);
}
