// PDF Viewer headless engine: draws PDF pages into canvases that the host page owns, with no
// iframe and no viewer UI (docs/sdk, "Headless engine"). For a host that draws its own viewer:
//
//   import { createEngine } from './pdfviewer-engine.mjs';      // or 'pdfviewer-embed/engine'
//   const engine = createEngine();
//   const doc = await engine.open('/files/report.pdf', { signal });
//   doc.pageCount; doc.pageSize(0);                              // { width, height } in points
//   await doc.renderPage(0, canvas, 1.5 * devicePixelRatio, { signal });
//   const text = await doc.textContent(0);
//   const lines = await doc.textItems(0);                        // [{ text, x, y, width, height, angle }]
//   const hits = await doc.search('total', { matchCase: true }); // [{ pageIndex, rects, before, match, after }]
//   doc.dispose(); engine.dispose();
//
// The engine runs in a dedicated Web Worker (js/render-worker.js, a .NET runtime started from the
// viewer's own _framework), so drawing never blocks the page. Importing this module touches no
// browser global (safe in server-side rendering); only calling it does. It runs no document
// JavaScript, sends no telemetry, and fetches nothing but the document the host names and the
// engine's own files (the runtime and the bundled fonts) from baseUrl.

const VERSION = '0.7.0';
const MAX_FILE_BYTES = 512 * 1024 * 1024;
const START_TIMEOUT_MS = 60000;
const CALL_TIMEOUT_MS = { docOpen: 60000, docRender: 60000, docText: 60000, docTextItems: 60000, docSearch: 60000, docClose: 10000 };
const MAX_QUERY_LENGTH = 1000;
const FONT_PATH = /^\/(?:[A-Za-z0-9_~-][A-Za-z0-9._~-]*\/)*$/;

/** Error codes, the same names as the embed SDK's PdfViewer.View.Enum.ErrorCode. */
export const ErrorCode = Object.freeze({
    INVALID_ARGUMENT: 'INVALID_ARGUMENT',
    FILE_NOT_FOUND: 'FILE_NOT_FOUND',
    HTTP_ERROR: 'HTTP_ERROR',
    NETWORK_ERROR: 'NETWORK_ERROR',
    NOT_A_PDF: 'NOT_A_PDF',
    TOO_LARGE: 'TOO_LARGE',
    PASSWORD_REQUIRED: 'PASSWORD_REQUIRED',
    WRONG_PASSWORD: 'WRONG_PASSWORD',
    CERTIFICATE_REQUIRED: 'CERTIFICATE_REQUIRED',
    ENCRYPTION_NOT_SUPPORTED: 'ENCRYPTION_NOT_SUPPORTED',
    VIEWER_LOAD_FAILED: 'VIEWER_LOAD_FAILED',
    CLOSED: 'CLOSED',
    VIEWER_ERROR: 'VIEWER_ERROR',
});

/** Every failure of the engine except a cancelled call (an AbortError). `code` is one of ErrorCode. */
export class PdfEngineError extends Error {
    constructor(code, message) {
        super(message);
        this.name = 'PdfEngineError';
        this.code = code;
    }
}

const fail = (code, message) => new PdfEngineError(code, message);

// The engine's open failures (ViewerOpenFailure in .NET) as error codes.
const OPEN_FAILURES = {
    NotReadable: ErrorCode.NOT_A_PDF,
    PasswordRequired: ErrorCode.PASSWORD_REQUIRED,
    WrongPassword: ErrorCode.WRONG_PASSWORD,
    CertificateRequired: ErrorCode.CERTIFICATE_REQUIRED,
    EncryptionNotSupportedHere: ErrorCode.ENCRYPTION_NOT_SUPPORTED,
    TooLarge: ErrorCode.TOO_LARGE,
    NetworkError: ErrorCode.NETWORK_ERROR,
};

function abortError(signal) {
    const reason = signal && signal.reason;
    if (reason instanceof Error && reason.name === 'AbortError') return reason;
    if (typeof DOMException === 'function') return new DOMException('The operation was aborted.', 'AbortError');
    const e = new Error('The operation was aborted.');
    e.name = 'AbortError';
    return e;
}

function checkSignal(signal) {
    if (signal === undefined || signal === null) return null;
    if (typeof signal !== 'object' || typeof signal.aborted !== 'boolean' || typeof signal.addEventListener !== 'function') {
        throw fail(ErrorCode.INVALID_ARGUMENT, 'signal must be an AbortSignal.');
    }
    return signal;
}

/** Rejects with an AbortError as soon as `signal` aborts; `cleanup` removes the listener. */
function untilAborted(signal) {
    let cleanup = () => {};
    const promise = new Promise((_, reject) => {
        if (!signal) return;
        const onAbort = () => reject(abortError(signal));
        signal.addEventListener('abort', onAbort, { once: true });
        cleanup = () => signal.removeEventListener('abort', onAbort);
    });
    promise.catch(() => {});
    return { promise, cleanup: () => cleanup() };
}

/** The folder of the engine files (baseUrl), as a URL ending in '/'. */
function baseOf(baseUrl, fallback) {
    const raw = baseUrl !== undefined && baseUrl !== null ? baseUrl : fallback;
    if (typeof raw !== 'string' && !(raw instanceof URL)) throw fail(ErrorCode.INVALID_ARGUMENT, 'baseUrl must be a URL.');
    let url;
    try {
        const page = typeof document !== 'undefined' && document && document.baseURI ? document.baseURI : undefined;
        url = page ? new URL(String(raw), page) : new URL(String(raw));
    } catch {
        throw fail(ErrorCode.INVALID_ARGUMENT, 'baseUrl is not a valid URL.');
    }
    if (url.protocol !== 'https:' && url.protocol !== 'http:') throw fail(ErrorCode.INVALID_ARGUMENT, 'baseUrl must be an http or https URL.');
    url.search = '';
    url.hash = '';
    if (!url.pathname.endsWith('/')) url.pathname += '/';
    return url;
}

/**
 * The fontBaseUrl option as the path the worker is given, or null for the default (the fonts/
 * folder next to the engine). The same rule as the embed SDK's fontBasePath and js/font-base.js:
 * on the engine's origin, a folder whose path has only letters, digits and . _ ~ -.
 */
function fontPathOf(fontBaseUrl, base) {
    if (fontBaseUrl === undefined || fontBaseUrl === null) return null;
    if (typeof fontBaseUrl !== 'string' && !(fontBaseUrl instanceof URL)) throw fail(ErrorCode.INVALID_ARGUMENT, 'fontBaseUrl must be a URL.');
    let url;
    try {
        url = new URL(String(fontBaseUrl), base);
    } catch {
        throw fail(ErrorCode.INVALID_ARGUMENT, 'fontBaseUrl is not a valid URL.');
    }
    if (url.origin !== base.origin) {
        throw fail(ErrorCode.INVALID_ARGUMENT, `fontBaseUrl must be on the engine's origin (${base.origin}): the engine fetches fonts from its own origin only.`);
    }
    let path = url.pathname;
    if (!path.endsWith('/')) path += '/';
    if (path.length > 512 || !FONT_PATH.test(path)) {
        throw fail(ErrorCode.INVALID_ARGUMENT, 'fontBaseUrl must be a folder whose path has only letters, digits and . _ ~ -.');
    }
    return path;
}

/** The address of the render worker for these options. */
function workerUrl(base, fontPath) {
    const url = new URL('js/render-worker.js', base);
    url.searchParams.set('v', VERSION);
    if (fontPath !== null) url.searchParams.set('fonts', fontPath);
    return url;
}

/** Starts the worker: directly on the page's origin, else through a module shim that imports it (CORS). */
function startWorker(url) {
    if (typeof Worker !== 'function') throw fail(ErrorCode.VIEWER_LOAD_FAILED, 'This browser has no Web Workers.');
    const sameOrigin = typeof location !== 'undefined' && location && location.origin === url.origin;
    if (sameOrigin) return { worker: new Worker(url, { type: 'module', name: 'pdf-engine' }), shim: null };
    const shim = URL.createObjectURL(new Blob([`import ${JSON.stringify(url.href)};\n`], { type: 'text/javascript' }));
    return { worker: new Worker(shim, { type: 'module', name: 'pdf-engine' }), shim };
}

/** The document's bytes: fetched from a URL, read from a Blob, or copied from an ArrayBuffer or a view. */
async function bytesOf(source, options, signal) {
    if (typeof Blob !== 'undefined' && source instanceof Blob) {
        if (source.size > MAX_FILE_BYTES) throw fail(ErrorCode.TOO_LARGE, 'The file is larger than 512 MB.');
        return await source.arrayBuffer();
    }
    if (source instanceof ArrayBuffer) {
        if (source.byteLength > MAX_FILE_BYTES) throw fail(ErrorCode.TOO_LARGE, 'The file is larger than 512 MB.');
        return source.slice(0);   // a copy: the caller's buffer is not detached by the transfer
    }
    if (ArrayBuffer.isView(source)) {
        if (source.byteLength > MAX_FILE_BYTES) throw fail(ErrorCode.TOO_LARGE, 'The file is larger than 512 MB.');
        return new Uint8Array(source.buffer, source.byteOffset, source.byteLength).slice().buffer;
    }
    if (typeof source !== 'string' && !(source instanceof URL)) {
        throw fail(ErrorCode.INVALID_ARGUMENT, 'The source must be a URL, an ArrayBuffer, a typed array or a Blob.');
    }
    let url;
    try {
        const page = typeof document !== 'undefined' && document && document.baseURI ? document.baseURI : undefined;
        url = page ? new URL(String(source), page) : new URL(String(source));
    } catch {
        throw fail(ErrorCode.INVALID_ARGUMENT, 'The source is not a valid URL.');
    }
    if (url.protocol !== 'https:' && url.protocol !== 'http:' && url.protocol !== 'blob:') {
        throw fail(ErrorCode.INVALID_ARGUMENT, 'The source URL must be http, https or blob.');
    }
    let response;
    try {
        response = await fetch(url, {
            signal: signal || undefined,
            headers: options.headers || undefined,
            credentials: options.withCredentials === true ? 'include' : 'same-origin',
        });
    } catch (e) {
        if (signal && signal.aborted) throw abortError(signal);
        throw fail(ErrorCode.NETWORK_ERROR, 'The file could not be fetched (network or CORS).');
    }
    if (response.status === 404) throw fail(ErrorCode.FILE_NOT_FOUND, 'The file was not found (HTTP 404).');
    if (!response.ok) throw fail(ErrorCode.HTTP_ERROR, `The file could not be fetched (HTTP ${response.status}).`);
    const length = Number(response.headers.get('content-length'));
    if (Number.isFinite(length) && length > MAX_FILE_BYTES) throw fail(ErrorCode.TOO_LARGE, 'The file is larger than 512 MB.');
    try {
        const buffer = await response.arrayBuffer();
        if (buffer.byteLength > MAX_FILE_BYTES) throw fail(ErrorCode.TOO_LARGE, 'The file is larger than 512 MB.');
        return buffer;
    } catch (e) {
        if (e instanceof PdfEngineError) throw e;
        if (signal && signal.aborted) throw abortError(signal);
        throw fail(ErrorCode.NETWORK_ERROR, 'The file could not be read.');
    }
}

/** A failure the worker reported, as an error with a code. */
function workerError(op, message) {
    const text = String(message || 'The engine failed.');
    if (op === 'docOpen') {
        const bar = text.indexOf('|');
        if (bar > 0 && OPEN_FAILURES[text.slice(0, bar)]) return fail(OPEN_FAILURES[text.slice(0, bar)], text.slice(bar + 1));
    }
    if (/document is closed/i.test(text)) return fail(ErrorCode.CLOSED, 'The document is closed.');
    return fail(ErrorCode.VIEWER_ERROR, text);
}

/** One worker and the documents open in it. Made by createEngine. */
class Engine {
    constructor(base, fontPath) {
        this._url = workerUrl(base, fontPath);
        this._started = null;     // Promise of the running worker
        this._worker = null;
        this._shim = null;
        this._calls = new Map();  // id -> { resolve, reject, op, timer }
        this._nextId = 0;
        this._tail = Promise.resolve();   // one call at a time, in order
        this._disposed = false;
        this._documents = new Set();
    }

    /** Opens a document from a URL, an ArrayBuffer (or typed array) or a Blob. */
    async open(source, options = {}) {
        if (options === null || typeof options !== 'object') throw fail(ErrorCode.INVALID_ARGUMENT, 'options must be an object.');
        const signal = checkSignal(options.signal);
        if (options.password !== undefined && options.password !== null && typeof options.password !== 'string') {
            throw fail(ErrorCode.INVALID_ARGUMENT, 'password must be a string.');
        }
        this._alive();
        if (signal && signal.aborted) throw abortError(signal);
        const [bytes] = await Promise.all([bytesOf(source, options, signal), this._start()]);
        const result = await this._call({ op: 'docOpen', bytes, password: options.password ?? null }, [bytes], signal,
            r => this._call({ op: 'docClose', handle: r.handle }).catch(() => {}));
        const doc = new PdfDocument(this, result.handle, result.pages);
        this._documents.add(doc);
        return doc;
    }

    /** Closes every document and stops the worker. Calls in progress reject with CLOSED. */
    dispose() {
        if (this._disposed) return;
        this._disposed = true;
        for (const doc of this._documents) doc._closed = true;
        this._documents.clear();
        this._stop(fail(ErrorCode.CLOSED, 'The engine was disposed.'));
    }

    _alive() {
        if (this._disposed) throw fail(ErrorCode.CLOSED, 'The engine was disposed.');
    }

    _start() {
        if (this._started) return this._started;
        this._started = new Promise((resolve, reject) => {
            let started;
            try {
                started = startWorker(this._url);
            } catch (e) {
                reject(e instanceof PdfEngineError ? e : fail(ErrorCode.VIEWER_LOAD_FAILED, 'The engine worker could not be started.'));
                return;
            }
            this._worker = started.worker;
            this._shim = started.shim;
            const timer = setTimeout(() => {
                this._stop(fail(ErrorCode.VIEWER_LOAD_FAILED, 'The engine did not start in time.'));
                reject(fail(ErrorCode.VIEWER_LOAD_FAILED, 'The engine did not start in time.'));
            }, START_TIMEOUT_MS);
            this._worker.onmessage = e => {
                const msg = e.data || {};
                if (msg.op === 'ready') {
                    clearTimeout(timer);
                    resolve();
                } else if (msg.op === 'failed') {
                    clearTimeout(timer);
                    const error = fail(ErrorCode.VIEWER_LOAD_FAILED, 'The engine failed to start: ' + String(msg.message || ''));
                    this._stop(error);
                    reject(error);
                } else {
                    this._answer(msg);
                }
            };
            this._worker.onerror = e => {
                clearTimeout(timer);
                if (e && typeof e.preventDefault === 'function') e.preventDefault();
                const error = fail(ErrorCode.VIEWER_LOAD_FAILED, 'The engine worker could not be loaded from ' + this._url.origin + '.');
                this._stop(error);
                reject(error);
            };
        });
        this._started.catch(() => {});
        return this._started;
    }

    /** Stops the worker and rejects every call waiting for it. */
    _stop(error) {
        if (this._worker) this._worker.terminate();
        this._worker = null;
        if (this._shim) URL.revokeObjectURL(this._shim);
        this._shim = null;
        this._started = Promise.reject(error);
        this._started.catch(() => {});
        for (const call of this._calls.values()) {
            clearTimeout(call.timer);
            call.reject(error);
        }
        this._calls.clear();
    }

    _answer(msg) {
        const call = this._calls.get(msg.id);
        if (!call) return;
        this._calls.delete(msg.id);
        clearTimeout(call.timer);
        if (msg.ok) call.resolve(msg.result);
        else call.reject(workerError(call.op, msg.message));
    }

    /**
     * Sends one call to the worker, after the calls before it. With `signal`: a call not sent yet
     * is dropped when it aborts, and a call in progress rejects at once with an AbortError (the
     * worker finishes it; `discard` then frees what it made).
     */
    _call(msg, transfer = [], signal = null, discard = null) {
        const run = async () => {
            if (signal && signal.aborted) throw abortError(signal);
            this._alive();
            await this._start();
            const worker = this._worker;
            if (!worker) throw fail(ErrorCode.CLOSED, 'The engine was disposed.');
            const id = ++this._nextId;
            return await new Promise((resolve, reject) => {
                const timer = setTimeout(() => {
                    this._stop(fail(ErrorCode.VIEWER_ERROR, 'The engine stopped answering.'));
                }, CALL_TIMEOUT_MS[msg.op] || 60000);
                this._calls.set(id, { resolve, reject, op: msg.op, timer });
                worker.postMessage({ ...msg, id }, transfer);
            });
        };
        const result = this._tail.then(run, run);
        this._tail = result.catch(() => {});
        if (!signal) return result;
        const aborted = untilAborted(signal);
        return Promise.race([result, aborted.promise]).then(
            value => { aborted.cleanup(); return value; },
            error => {
                aborted.cleanup();
                if (discard && error && error.name === 'AbortError') result.then(discard, () => {});
                throw error;
            });
    }
}

/** A document open in the engine. Made by Engine.open. Page indexes are 0-based. */
class PdfDocument {
    constructor(engine, handle, info) {
        this._engine = engine;
        this._handle = handle;
        this._closed = false;
        const pages = [];
        for (let i = 0; i + 2 < info.length; i += 3) {
            pages.push(Object.freeze({ width: info[i], height: info[i + 1], rotation: info[i + 2] }));
        }
        /** The number of pages. */
        this.pageCount = pages.length;
        /** Each page's size as shown, in PDF points (1/72 inch, its /Rotate applied), and its /Rotate in degrees. */
        this.pages = Object.freeze(pages);
    }

    /** Page `index`'s size as shown, in points: { width, height }. */
    pageSize(index) {
        const page = this.pages[this._index(index)];
        return { width: page.width, height: page.height };
    }

    /**
     * Draws page `index` into `canvas` (an HTMLCanvasElement or OffscreenCanvas) at `scale` pixels
     * per point (multiply by devicePixelRatio for a sharp page). The canvas is resized to the
     * page's pixel size. Resolves with { width, height, scale }: the scale can be lower than
     * asked for a page larger than 4096 x 4096 pixels. Calls run one at a time, in order; with a
     * `signal`, a call not started yet is dropped and one in progress rejects at once.
     */
    async renderPage(index, canvas, scale, options = {}) {
        const page = this._index(index);
        if (!canvas || typeof canvas.getContext !== 'function') {
            throw fail(ErrorCode.INVALID_ARGUMENT, 'canvas must be an HTMLCanvasElement or an OffscreenCanvas.');
        }
        if (typeof scale !== 'number' || !Number.isFinite(scale) || scale <= 0 || scale > 64) {
            throw fail(ErrorCode.INVALID_ARGUMENT, 'scale must be a number above 0 and at most 64.');
        }
        const signal = checkSignal(options && options.signal);
        this._alive();
        const result = await this._engine._call({ op: 'docRender', handle: this._handle, page: page + 1, scale }, [], signal,
            r => r && r.bitmap && r.bitmap.close());
        try {
            if (signal && signal.aborted) throw abortError(signal);
            this._alive();
            canvas.width = result.width;
            canvas.height = result.height;
            const context = canvas.getContext('2d');
            if (!context) throw fail(ErrorCode.INVALID_ARGUMENT, 'The canvas has no 2D context (is another context in use?).');
            context.drawImage(result.bitmap, 0, 0);
        } finally {
            result.bitmap.close();
        }
        return { width: result.width, height: result.height, scale: result.scale };
    }

    /** The plain text of page `index`, in reading order. */
    async textContent(index, options = {}) {
        const page = this._index(index);
        const signal = checkSignal(options && options.signal);
        this._alive();
        return await this._engine._call({ op: 'docText', handle: this._handle, page: page + 1 }, [], signal);
    }

    /**
     * The lines of text of page `index` with their places: [{ text, x, y, width, height, angle }].
     * The box holds the line's characters, in points from the top-left of the page as shown (as
     * pageSize gives it); angle is the direction of the text in degrees (0: left to right).
     */
    async textItems(index, options = {}) {
        const page = this._index(index);
        const signal = checkSignal(options && options.signal);
        this._alive();
        return await this._engine._call({ op: 'docTextItems', handle: this._handle, page: page + 1 }, [], signal);
    }

    /**
     * The matches of `term` on page `index`: [{ pageIndex, rects, before, match, after }], each
     * rect { x, y, width, height } in points from the top-left of the page as shown. Options:
     * matchCase, wholeWord, signal.
     */
    async searchPage(index, term, options = {}) {
        const page = this._index(index);
        const query = searchTerm(term);
        const { matchCase, wholeWord, signal } = searchOptions(options);
        this._alive();
        const hits = await this._engine._call({ op: 'docSearch', handle: this._handle, page: page + 1, query, matchCase, wholeWord }, [], signal);
        return hits.map(h => ({
            pageIndex: page,
            rects: h.rects.map(([x, y, width, height]) => ({ x, y, width, height })),
            before: h.before, match: h.match, after: h.after,
        }));
    }

    /**
     * Every match of `term` in the document, page by page: the same results as searchPage, in page
     * order. Options: matchCase, wholeWord, signal, and onProgress(pagesSearched, pageCount),
     * called after each page. An aborted signal stops between pages and rejects with an AbortError.
     */
    async search(term, options = {}) {
        searchTerm(term);
        const { signal } = searchOptions(options);
        const onProgress = options && options.onProgress;
        if (onProgress !== undefined && onProgress !== null && typeof onProgress !== 'function') {
            throw fail(ErrorCode.INVALID_ARGUMENT, 'onProgress must be a function.');
        }
        const all = [];
        for (let i = 0; i < this.pageCount; i++) {
            if (signal && signal.aborted) throw abortError(signal);
            all.push(...await this.searchPage(i, term, options));
            if (onProgress) onProgress(i + 1, this.pageCount);
        }
        return all;
    }

    /** Closes the document and frees its memory in the engine. Calls in progress reject with CLOSED. */
    dispose() {
        if (this._closed) return;
        this._closed = true;
        this._engine._documents.delete(this);
        if (!this._engine._disposed) this._engine._call({ op: 'docClose', handle: this._handle }).catch(() => {});
    }

    _alive() {
        if (this._closed) throw fail(ErrorCode.CLOSED, 'The document is closed.');
    }

    _index(index) {
        if (!Number.isInteger(index) || index < 0 || index >= this.pageCount) {
            throw fail(ErrorCode.INVALID_ARGUMENT, `The page index must be a whole number from 0 to ${this.pageCount - 1}.`);
        }
        return index;
    }
}

function searchTerm(term) {
    if (typeof term !== 'string' || !term.trim() || term.length > MAX_QUERY_LENGTH) {
        throw fail(ErrorCode.INVALID_ARGUMENT, `The search term must be a string of 1 to ${MAX_QUERY_LENGTH} characters, not only spaces.`);
    }
    return term;
}

function searchOptions(options) {
    if (options === null || typeof options !== 'object') throw fail(ErrorCode.INVALID_ARGUMENT, 'options must be an object.');
    for (const key of ['matchCase', 'wholeWord']) {
        if (options[key] !== undefined && options[key] !== null && typeof options[key] !== 'boolean') {
            throw fail(ErrorCode.INVALID_ARGUMENT, `${key} must be true or false.`);
        }
    }
    return { matchCase: options.matchCase === true, wholeWord: options.wholeWord === true, signal: checkSignal(options.signal) };
}

/**
 * A headless engine: one Web Worker, started at the first open. Options:
 * - baseUrl: the folder of the engine files (the viewer's folder: js/, _framework/, fonts/).
 *   Default: the folder of this module. On another origin than the page, that server must allow
 *   CORS for these files.
 * - fontBaseUrl: a folder of the bundled fonts on the same origin as baseUrl (default baseUrl + fonts/).
 */
export function createEngine(options = {}) {
    if (options === null || typeof options !== 'object') throw fail(ErrorCode.INVALID_ARGUMENT, 'options must be an object.');
    const base = baseOf(options.baseUrl, new URL('./', import.meta.url));
    return new Engine(base, fontPathOf(options.fontBaseUrl, base));
}

/** The engine's version (the embed SDK's version). */
export const version = VERSION;

export const _internals = Object.freeze({ baseOf, fontPathOf, workerUrl, workerError, bytesOf, MAX_FILE_BYTES });
