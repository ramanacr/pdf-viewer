// The opt-in render worker (index.html?renderInWorker=1): a dedicated module worker that starts a
// second, render-only .NET runtime from the app's own _framework and draws pages there, so that
// the page's thread stays free for scrolling and input. It needs no SharedArrayBuffer and no
// COOP/COEP headers: the two runtimes share nothing and talk by postMessage. The PDF bytes come in
// as an ArrayBuffer; each page goes back as an ImageBitmap (transferred, not copied). It runs no
// document JavaScript and sends nothing over the network but same-origin requests for the
// runtime's files and the bundled fonts.
//
// Messages in:  { op: 'open', id, bytes, password } | { op: 'render', id, page, scale, night } | { op: 'close', id }
// Messages out: { op: 'ready' } | { op: 'failed', message } | { id, ok, result | message }
//
// The headless engine (pdfviewer-engine.mjs) uses the same worker with documents of its own,
// several at a time, each under a handle:
//   { op: 'docOpen', id, bytes, password }       -> { handle, pages: [width, height, rotation, ...] }
//   { op: 'docRender', id, handle, page, scale } -> the same result as 'render'
//   { op: 'docText', id, handle, page }          -> the page's text
//   { op: 'docTextItems', id, handle, page }     -> the page's lines with their boxes (JSON)
//   { op: 'docSearch', id, handle, page, query, matchCase, wholeWord } -> the page's matches (JSON)
//   { op: 'docClose', id, handle }               -> null
//   { op: 'docOpenRanged', id, file, length, password } -> as docOpen, the file read by ranges:
//     the worker asks for each range with { op: 'fetchRange', file, requestId, start, end } (end
//     exclusive), and the engine answers with { op: 'rangeData', file, requestId, ok, data | code,
//     message }. Answers skip the queue: an open or a render waits for them.
// An answer to a call on a document read by ranges carries `pages` (as docOpen's) when a page's
// size changed since the last answer. Pages are 1-based here.

import { fontFilePath } from './font-base.js?v=10';

const queue = [];
let exports = null;

// dotnet.js (9.0) decides when it is evaluated what kind of worker it runs in: a worker that has
// a message handler then, and no dotnetSidecar flag, is taken for one of the multithreaded
// runtime's pthread workers, and its start waits forever for the core assemblies (the promise
// coreAssetsInMemory is never resolved there). The flag says this worker runs a runtime of its own.
globalThis.dotnetSidecar = true;

// Started by the headless engine from a page on another origin, this worker runs at a blob: URL
// of that page, and the runtime's files are cross-origin requests. dotnet.js asks for some of them
// with credentials: 'include', which a server that allows any origin (Access-Control-Allow-Origin:
// *, as GitHub Pages) refuses. These are static files that need no cookies, so they go without.
if (self.location.protocol === 'blob:') {
    const fetchWithCookies = globalThis.fetch.bind(globalThis);
    globalThis.fetch = (input, init) =>
        fetchWithCookies(input, init && init.credentials === 'include' ? { ...init, credentials: 'same-origin' } : init);
}
// One message at a time, in order: a render waits for the open before it.
let chain = Promise.resolve();
const run = msg => (chain = chain.then(() => handle(msg)));
self.onmessage = e => {
    const msg = e.data;
    if (msg && msg.op === 'rangeData') receiveRange(msg);
    else if (exports) run(msg);
    else queue.push(msg);
};

/** A range the engine fetched, for the document waiting for it. Never queued: the call in progress waits for it. */
function receiveRange(msg) {
    if (!exports || !Number.isInteger(msg.file) || !Number.isInteger(msg.requestId)) return;
    const ok = msg.ok === true && msg.data instanceof ArrayBuffer;
    try {
        exports.ReceiveRange(msg.file, msg.requestId, ok, ok ? null : String(msg.code ?? 'NETWORK_ERROR'),
            ok ? null : String(msg.message ?? 'The range could not be fetched.'), ok ? new Uint8Array(msg.data) : null);
    } catch {
        // A malformed answer: its request times out and fails.
    }
}

/** A range request of a document read by ranges, to the engine (JSON from EmbedProtocol.FetchRange). */
function postRange(json) {
    const r = JSON.parse(json);
    self.postMessage({ op: 'fetchRange', file: r.file, requestId: r.requestId, start: r.start, end: r.end });
}

/** The answer to a call, with the page sizes when they changed (a document read by ranges). */
function answer(msg, result, transfer) {
    const out = { id: msg.id, ok: true, result };
    if (Number.isInteger(msg.handle)) {
        const pages = exports.TakePageInfo(msg.handle);
        if (pages.length) out.pages = Array.from(pages);
    }
    self.postMessage(out, transfer);
}

const pending = new Map();   // render id -> the bitmap delivered during that call
const fonts = new Map();     // font file -> bytes, between fetchFont and takeFont

function deliver(id, view, width, height, scale, interpretMs, drawMs, textWithoutFont, imagesNotDecoded) {
    const bytes = view.slice();                       // a copy out of WebAssembly memory
    const words = new Uint32Array(bytes.buffer, bytes.byteOffset, bytes.byteLength >> 2);
    for (let i = 0; i < words.length; i++) {
        const p = words[i];                           // BGRA to RGBA, as viewer.js does
        words[i] = (p & 0xff00ff00) | ((p & 0xff) << 16) | ((p >>> 16) & 0xff);
    }
    pending.set(id, { pixels: new ImageData(new Uint8ClampedArray(bytes.buffer), width, height), width, height, scale, interpretMs, drawMs, textWithoutFont, imagesNotDecoded });
}

// The frame's font folder (EmbedFrame.FontBase), as viewer.js passed it in this worker's address;
// font-base.js checks it again. Without one, the default folder next to the app. The page's
// Content-Security-Policy does not cover this worker, so this check is what keeps font requests
// on this origin.
const fontBase = new URL(import.meta.url).searchParams.get('fonts');

async function fetchFont(file, reload) {
    const path = fontFilePath(file, fontBase, '../fonts/');
    if (path === null) return -1;
    try {
        const response = await fetch(new URL(path, import.meta.url), { credentials: 'same-origin', cache: reload === true ? 'reload' : 'default' });
        if (!response.ok) return -1;
        const bytes = new Uint8Array(await response.arrayBuffer());
        fonts.set(file, bytes);
        return bytes.length;
    } catch {
        return -1;
    }
}

function takeFont(file, view) {
    const bytes = fonts.get(file);
    fonts.delete(file);
    if (bytes) view.set(bytes);
}

async function handle(msg) {
    try {
        switch (msg.op) {
            case 'open': {
                const pages = await exports.Open(new Uint8Array(msg.bytes), msg.password ?? null);
                self.postMessage({ id: msg.id, ok: true, result: { pages } });
                break;
            }
            case 'render':
            case 'docRender': {
                const started = performance.now();
                if (msg.op === 'render') await exports.Render(msg.id, msg.page, msg.scale, msg.night);
                else await exports.RenderDocument(msg.handle, msg.id, msg.page, msg.scale);
                const r = pending.get(msg.id);
                pending.delete(msg.id);
                const bitmap = await createImageBitmap(r.pixels);
                answer(msg, { bitmap, width: r.width, height: r.height, scale: r.scale, interpretMs: r.interpretMs, drawMs: r.drawMs,
                              textWithoutFont: r.textWithoutFont, imagesNotDecoded: r.imagesNotDecoded, workerMs: performance.now() - started },
                       [bitmap]);
                break;
            }
            case 'close':
                await exports.Close();
                self.postMessage({ id: msg.id, ok: true, result: null });
                break;
            case 'docOpen': {
                const handle = await exports.OpenDocument(new Uint8Array(msg.bytes), msg.password ?? null);
                self.postMessage({ id: msg.id, ok: true, result: { handle, pages: Array.from(exports.PageInfo(handle)) } });
                break;
            }
            case 'docOpenRanged': {
                const handle = await exports.OpenDocumentRanged(msg.file, msg.length, msg.password ?? null);
                exports.TakePageInfo(handle);
                self.postMessage({ id: msg.id, ok: true, result: { handle, pages: Array.from(exports.PageInfo(handle)) } });
                break;
            }
            case 'docText':
                answer(msg, await exports.PageText(msg.handle, msg.page));
                break;
            case 'docTextItems':
                answer(msg, JSON.parse(await exports.PageTextItems(msg.handle, msg.page)));
                break;
            case 'docSearch':
                answer(msg, JSON.parse(await exports.SearchPage(msg.handle, msg.page, String(msg.query), msg.matchCase === true, msg.wholeWord === true)));
                break;
            case 'docClose':
                await exports.CloseDocument(msg.handle);
                self.postMessage({ id: msg.id, ok: true, result: null });
                break;
            default:
                self.postMessage({ id: msg.id, ok: false, message: 'Unknown operation.' });
        }
    } catch (e) {
        pending.delete(msg.id);
        // The failure's type and message only; never document content.
        self.postMessage({ id: msg.id, ok: false, message: String(e?.message ?? e) });
    }
}

try {
    const { dotnet } = await import('../_framework/dotnet.js');
    const runtime = await dotnet
        // An absolute address: started by the headless engine from another origin, this worker's
        // own address is a blob: URL, which a relative name would be taken from.
        .withConfigSrc(new URL('../_framework/blazor.boot.json', import.meta.url).href)
        .withConfig({ cacheBootResources: false })
        .create();
    runtime.setModuleImports('render-worker', { deliver, fetchFont, takeFont, postRange });
    const config = runtime.getConfig();
    const all = await runtime.getAssemblyExports(config.mainAssemblyName + '.dll');
    exports = all.PdfViewer.Web.Interop.RenderWorkerExports;
    self.postMessage({ op: 'ready' });
    for (const msg of queue.splice(0)) run(msg);
} catch (e) {
    self.postMessage({ op: 'failed', message: String(e?.message ?? e) });
}
