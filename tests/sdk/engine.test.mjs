// Tests of the headless engine (src/PdfViewer.Web/wwwroot/pdfviewer-engine.mjs) without a
// browser: its import touches no browser global, its options are checked as the embed SDK's,
// sources are read, and its calls to the render worker (a fake one here) run in order, can be
// cancelled and give the page sizes, text and pixels back. The real worker and engine are
// covered by the web demo build and a browser run (docs/sdk, "Headless engine").
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

// The import must work with no browser global at all (server-side rendering).
for (const name of ['document', 'window', 'location', 'Worker']) assert.equal(name in globalThis, false, `${name} is defined before the import`);
const engineModule = await import('../../src/PdfViewer.Web/wwwroot/pdfviewer-engine.mjs');
const { createEngine, ErrorCode, PdfEngineError, _internals } = engineModule;
const cases = JSON.parse(readFileSync(new URL('./font-base-cases.json', import.meta.url), 'utf8'));
const BASE = 'https://viewer.example/pdf/';

const rejectsWith = (promise, code) => assert.rejects(promise, e => e instanceof PdfEngineError && e.code === code);
const throwsWith = (fn, code) => assert.throws(fn, e => e instanceof PdfEngineError && e.code === code);

test('the import touches no browser global, and creating an engine starts nothing', () => {
    const engine = createEngine({ baseUrl: BASE });
    assert.equal(engine._worker, null);
    assert.equal(engine._url.href, BASE + 'js/render-worker.js?v=' + engineModule.version);
    engine.dispose();
});

test('baseUrl must be an http or https URL, and becomes a folder', () => {
    assert.equal(_internals.baseOf('https://viewer.example/pdf?x=1#y').href, 'https://viewer.example/pdf/');
    throwsWith(() => createEngine({ baseUrl: 'ftp://viewer.example/' }), ErrorCode.INVALID_ARGUMENT);
    throwsWith(() => createEngine({ baseUrl: 'not a url' }), ErrorCode.INVALID_ARGUMENT);
    throwsWith(() => createEngine({ baseUrl: 42 }), ErrorCode.INVALID_ARGUMENT);
    throwsWith(() => createEngine(null), ErrorCode.INVALID_ARGUMENT);
});

test('fontBaseUrl follows the shared font folder rule, on the engine origin only', () => {
    const base = new URL(BASE);
    for (const path of cases.valid) assert.equal(_internals.fontPathOf(path, base), path, path);
    for (const path of cases.invalid) {
        // Paths the URL parser turns into a valid one (as the embed SDK) are not checked here.
        let parsed;
        try { parsed = new URL(path, base); } catch { parsed = null; }
        if (parsed && parsed.origin === base.origin && /^\/(?:[A-Za-z0-9_~-][A-Za-z0-9._~-]*\/)*$/.test(parsed.pathname.endsWith('/') ? parsed.pathname : parsed.pathname + '/')) continue;
        throwsWith(() => _internals.fontPathOf(path, base), ErrorCode.INVALID_ARGUMENT);
    }
    throwsWith(() => _internals.fontPathOf('https://elsewhere.example/fonts/', base), ErrorCode.INVALID_ARGUMENT);
    assert.equal(_internals.workerUrl(base, '/static/fonts/').searchParams.get('fonts'), '/static/fonts/');
});

test('worker failures become error codes, never document content', () => {
    assert.equal(_internals.workerError('docOpen', 'PasswordRequired|This document needs a password.').code, ErrorCode.PASSWORD_REQUIRED);
    assert.equal(_internals.workerError('docOpen', 'WrongPassword|The password is wrong.').code, ErrorCode.WRONG_PASSWORD);
    assert.equal(_internals.workerError('docOpen', 'NotReadable|Not a PDF.').code, ErrorCode.NOT_A_PDF);
    assert.equal(_internals.workerError('docOpen', 'NotReadable|Not a PDF.').message, 'Not a PDF.');
    assert.equal(_internals.workerError('docText', 'The document is closed.').code, ErrorCode.CLOSED);
    assert.equal(_internals.workerError('docRender', 'Boom').code, ErrorCode.VIEWER_ERROR);
    // A file read by ranges: a range that failed after the open.
    assert.equal(_internals.workerError('docRender', 'NetworkError|The file could not be read.').code, ErrorCode.NETWORK_ERROR);
    assert.equal(_internals.workerError('docRender', 'toString|x').code, ErrorCode.VIEWER_ERROR);
});

test('sources: an ArrayBuffer is copied, a view and a Blob are read', async () => {
    const original = new Uint8Array([37, 80, 68, 70]).buffer;
    const copy = await _internals.bytesOf(original, {}, null);
    assert.notEqual(copy, original);
    assert.deepEqual(new Uint8Array(copy), new Uint8Array(original));
    const view = new Uint8Array([1, 2, 3, 4, 5]).subarray(1, 4);
    assert.deepEqual(new Uint8Array(await _internals.bytesOf(view, {}, null)), new Uint8Array([2, 3, 4]));
    assert.deepEqual(new Uint8Array(await _internals.bytesOf(new Blob([new Uint8Array([9, 8])]), {}, null)), new Uint8Array([9, 8]));
    await rejectsWith(_internals.bytesOf(42, {}, null), ErrorCode.INVALID_ARGUMENT);
    await rejectsWith(_internals.bytesOf('file:///etc/passwd', {}, null), ErrorCode.INVALID_ARGUMENT);
});

test('sources: a URL is fetched with the caller\'s signal, headers and credentials', async () => {
    const saved = globalThis.fetch;
    try {
        let seen;
        globalThis.fetch = async (url, init) => {
            seen = { url: String(url), init };
            if (String(url).endsWith('/missing.pdf')) return new Response(null, { status: 404 });
            if (String(url).endsWith('/broken.pdf')) return new Response(null, { status: 500 });
            return new Response(new Uint8Array([37, 80]), { status: 200 });
        };
        const controller = new AbortController();
        const bytes = await _internals.bytesOf('https://files.example/a.pdf', { headers: { Authorization: 'Bearer t' }, withCredentials: true }, controller.signal);
        assert.equal(bytes.byteLength, 2);
        assert.equal(seen.init.signal, controller.signal);
        assert.equal(seen.init.credentials, 'include');
        assert.equal(seen.init.headers.Authorization, 'Bearer t');
        await rejectsWith(_internals.bytesOf('https://files.example/missing.pdf', {}, null), ErrorCode.FILE_NOT_FOUND);
        await rejectsWith(_internals.bytesOf('https://files.example/broken.pdf', {}, null), ErrorCode.HTTP_ERROR);
        globalThis.fetch = async (_, init) => { init.signal.throwIfAborted(); throw new TypeError('network'); };
        await rejectsWith(_internals.bytesOf('https://files.example/a.pdf', {}, new AbortController().signal), ErrorCode.NETWORK_ERROR);
        const aborted = new AbortController();
        aborted.abort();
        await assert.rejects(_internals.bytesOf('https://files.example/a.pdf', {}, aborted.signal), e => e.name === 'AbortError');
    } finally {
        globalThis.fetch = saved;
    }
});

// A fake render worker: answers the headless operations as render-worker.js does, with a
// document of two pages (A4 portrait, and a letter page turned by /Rotate 90).
class FakeWorker {
    static last = null;
    constructor(url, options) {
        this.url = String(url);
        this.options = options;
        this.posted = [];
        this.terminated = false;
        this.hold = false;           // keep render answers until release()
        this.held = [];
        this.open = new Set();
        FakeWorker.last = this;
        queueMicrotask(() => this.onmessage({ data: { op: 'ready' } }));
    }
    postMessage(msg) {
        this.posted.push(msg);
        const answer = result => queueMicrotask(() => !this.terminated && this.onmessage({ data: { id: msg.id, ok: true, result } }));
        switch (msg.op) {
            case 'docOpen':
                if (msg.password === 'wrong') {
                    queueMicrotask(() => this.onmessage({ data: { id: msg.id, ok: false, message: 'WrongPassword|The password does not open this document.' } }));
                    return;
                }
                this.open.add(7);
                answer({ handle: 7, pages: [595.28, 841.89, 0, 792, 612, 90] });
                break;
            case 'docRender': {
                const bitmap = { width: Math.round(this.size(msg.page)[0] * msg.scale), height: Math.round(this.size(msg.page)[1] * msg.scale), closed: false, close() { this.closed = true; } };
                const result = { bitmap, width: bitmap.width, height: bitmap.height, scale: msg.scale };
                if (msg.handle === 9 && msg.page === 2) {
                    queueMicrotask(() => this.onmessage({ data: { id: msg.id, ok: true, result, pages: [595.28, 841.89, 0, 792, 612, 90] } }));
                    break;
                }
                if (this.hold) this.held.push(() => answer(result));
                else answer(result);
                break;
            }
            case 'docText':
                answer(`Text of page ${msg.page}`);
                break;
            case 'docTextItems':
                answer([{ text: `Title ${msg.page}`, x: 72, y: 64, width: 120, height: 30, angle: 0 }]);
                break;
            case 'docSearch':
                answer(msg.page === 2 && (msg.matchCase ? msg.query === 'Total' : msg.query.toLowerCase() === 'total')
                    ? [{ rects: [[72, 100, 30, 12]], before: 'The ', match: 'Total', after: ' is' }] : []);
                break;
            case 'docClose':
                this.open.delete(msg.handle);
                answer(null);
                break;
            case 'docOpenRanged':
                // As the real worker: asks for the end of the file, and opens once it has it.
                this.rangedOpen = msg;
                queueMicrotask(() => this.onmessage({ data: { op: 'fetchRange', file: msg.file, requestId: 1, start: msg.length - 16, end: msg.length } }));
                break;
            case 'rangeData': {
                this.ranges = [...(this.ranges ?? []), msg];
                const open = this.rangedOpen;
                if (open && msg.requestId === 1) {
                    this.rangedOpen = null;
                    if (!msg.ok) {
                        queueMicrotask(() => this.onmessage({ data: { id: open.id, ok: false, message: 'NetworkError|The file could not be read.' } }));
                        break;
                    }
                    this.open.add(9);
                    // Page 2 is not read yet: the first page's size, until it is drawn.
                    queueMicrotask(() => this.onmessage({ data: { id: open.id, ok: true, result: { handle: 9, pages: [595.28, 841.89, 0, 595.28, 841.89, 0] } } }));
                }
                break;
            }
        }
    }
    size(page) { return page === 1 ? [595.28, 841.89] : [792, 612]; }
    release() { for (const send of this.held.splice(0)) send(); }
    terminate() { this.terminated = true; }
}

class FakeCanvas {
    constructor() { this.width = 0; this.height = 0; this.drawn = []; }
    getContext(kind) { assert.equal(kind, '2d'); return { drawImage: (bitmap, x, y) => this.drawn.push({ bitmap, x, y }) }; }
}

async function withBrowser(run) {
    globalThis.Worker = FakeWorker;
    globalThis.location = { origin: 'https://viewer.example' };
    globalThis.fetch = async () => new Response(new Uint8Array([37, 80, 68, 70]), { status: 200 });
    try {
        await run();
    } finally {
        delete globalThis.Worker;
        delete globalThis.location;
        delete globalThis.fetch;
    }
}

test('open gives the page count and sizes in points, with /Rotate applied and reported', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    const doc = await engine.open('https://viewer.example/files/a.pdf');
    assert.equal(FakeWorker.last.url, BASE + 'js/render-worker.js?v=' + engineModule.version);
    assert.equal(FakeWorker.last.options.type, 'module');
    assert.equal(doc.pageCount, 2);
    assert.deepEqual(doc.pageSize(0), { width: 595.28, height: 841.89 });
    assert.deepEqual(doc.pageSize(1), { width: 792, height: 612 });
    assert.equal(doc.pages[1].rotation, 90);
    throwsWith(() => doc.pageSize(2), ErrorCode.INVALID_ARGUMENT);
    throwsWith(() => doc.pageSize(-1), ErrorCode.INVALID_ARGUMENT);
    assert.equal(await doc.textContent(1), 'Text of page 2');   // 0-based here, 1-based in the worker
    engine.dispose();
}));

test('textItems and search: lines with their boxes, matches page by page with their options', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    const doc = await engine.open(new ArrayBuffer(4));
    assert.deepEqual(await doc.textItems(1), [{ text: 'Title 2', x: 72, y: 64, width: 120, height: 30, angle: 0 }]);
    const progress = [];
    const hits = await doc.search('total', { onProgress: (done, of) => progress.push([done, of]) });
    assert.deepEqual(hits, [{ pageIndex: 1, rects: [{ x: 72, y: 100, width: 30, height: 12 }], before: 'The ', match: 'Total', after: ' is' }]);
    assert.deepEqual(progress, [[1, 2], [2, 2]]);
    assert.deepEqual(await doc.search('total', { matchCase: true }), []);
    const sent = FakeWorker.last.posted.filter(m => m.op === 'docSearch').at(-1);
    assert.deepEqual([sent.page, sent.matchCase, sent.wholeWord], [2, true, false]);
    assert.equal((await doc.searchPage(1, 'Total', { matchCase: true, wholeWord: true })).length, 1);
    await rejectsWith(doc.search('   '), ErrorCode.INVALID_ARGUMENT);
    await rejectsWith(doc.search('x'.repeat(1001)), ErrorCode.INVALID_ARGUMENT);
    await rejectsWith(doc.search('total', { matchCase: 'yes' }), ErrorCode.INVALID_ARGUMENT);
    await rejectsWith(doc.search('total', { onProgress: 3 }), ErrorCode.INVALID_ARGUMENT);
    const stop = new AbortController();
    stop.abort();
    await assert.rejects(doc.search('total', { signal: stop.signal }), e => e.name === 'AbortError');
    engine.dispose();
}));

test('a wrong password gives WRONG_PASSWORD', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    await rejectsWith(engine.open(new ArrayBuffer(4), { password: 'wrong' }), ErrorCode.WRONG_PASSWORD);
    engine.dispose();
}));

test('renderPage draws into the host canvas at the given scale', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    const doc = await engine.open(new ArrayBuffer(4));
    const canvas = new FakeCanvas();
    const result = await doc.renderPage(0, canvas, 2);
    assert.deepEqual(result, { width: 1191, height: 1684, scale: 2, imagesNotDrawn: 0, textNotDrawn: 0 });
    assert.equal(canvas.width, 1191);
    assert.equal(canvas.height, 1684);
    assert.equal(canvas.drawn.length, 1);
    assert.equal(canvas.drawn[0].bitmap.closed, true);
    await rejectsWith(doc.renderPage(0, canvas, 0), ErrorCode.INVALID_ARGUMENT);
    await rejectsWith(doc.renderPage(0, {}, 1), ErrorCode.INVALID_ARGUMENT);
    engine.dispose();
}));

test('renders of different pages can be asked at once; they run in order', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    const doc = await engine.open(new ArrayBuffer(4));
    const a = new FakeCanvas(), b = new FakeCanvas();
    const [ra, rb] = await Promise.all([doc.renderPage(0, a, 1), doc.renderPage(1, b, 1)]);
    assert.equal(ra.width, 595);
    assert.equal(rb.width, 792);
    const renders = FakeWorker.last.posted.filter(m => m.op === 'docRender').map(m => m.page);
    assert.deepEqual(renders, [1, 2]);
    engine.dispose();
}));

test('a render cancelled before it starts never reaches the engine; one in progress rejects at once', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    const doc = await engine.open(new ArrayBuffer(4));
    const worker = FakeWorker.last;
    worker.hold = true;
    const first = new AbortController(), second = new AbortController();
    const canvas1 = new FakeCanvas(), canvas2 = new FakeCanvas();
    const p1 = doc.renderPage(0, canvas1, 1, { signal: first.signal });
    const p2 = doc.renderPage(1, canvas2, 1, { signal: second.signal });
    await new Promise(r => setTimeout(r, 0));
    second.abort();                       // still waiting behind page 1
    first.abort();                        // in progress in the worker
    await assert.rejects(p1, e => e.name === 'AbortError');
    await assert.rejects(p2, e => e.name === 'AbortError');
    worker.release();
    await new Promise(r => setTimeout(r, 0));
    assert.deepEqual(worker.posted.filter(m => m.op === 'docRender').map(m => m.page), [1]);
    assert.equal(canvas1.drawn.length, 0);
    assert.equal(canvas2.drawn.length, 0);
    // The engine goes on: the next render works.
    worker.hold = false;
    assert.equal((await doc.renderPage(1, new FakeCanvas(), 1)).width, 792);
    engine.dispose();
}));

test('an open cancelled while the engine works closes what it opened', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    const controller = new AbortController();
    const opening = engine.open(new ArrayBuffer(4), { signal: controller.signal });
    controller.abort();
    await assert.rejects(opening, e => e.name === 'AbortError');
    await new Promise(r => setTimeout(r, 0));
    assert.equal(FakeWorker.last.open.size, 0);
    const already = new AbortController();
    already.abort();
    await assert.rejects(engine.open(new ArrayBuffer(4), { signal: already.signal }), e => e.name === 'AbortError');
    engine.dispose();
}));

test('dispose closes the document; later calls reject with CLOSED', () => withBrowser(async () => {
    const engine = createEngine({ baseUrl: BASE });
    const doc = await engine.open(new ArrayBuffer(4));
    const worker = FakeWorker.last;
    doc.dispose();
    doc.dispose();                         // twice is fine
    await new Promise(r => setTimeout(r, 0));
    assert.equal(worker.open.size, 0);
    await rejectsWith(doc.renderPage(0, new FakeCanvas(), 1), ErrorCode.CLOSED);
    await rejectsWith(doc.textContent(0), ErrorCode.CLOSED);
    engine.dispose();
    assert.equal(worker.terminated, true);
    await rejectsWith(engine.open(new ArrayBuffer(4)), ErrorCode.CLOSED);
}));

test('an engine on another origin starts its worker through a module shim', () => withBrowser(async () => {
    globalThis.location = { origin: 'https://host.example' };
    const engine = createEngine({ baseUrl: BASE });
    await engine.open(new ArrayBuffer(4));
    assert.match(FakeWorker.last.url, /^blob:/);
    const shim = engine._shim;
    assert.ok(shim);
    engine.dispose();
    assert.equal(engine._shim, null);
}));

// A file on a server that answers ranges, for the fake fetch: `options` change its behaviour.
const MB = 1024 * 1024;
function rangeServer(size, options = {}) {
    const file = new Uint8Array(size).map((_, i) => (i * 31) & 255);
    const calls = [];
    globalThis.fetch = async (url, init) => {
        const headers = new Headers(init.headers);
        const range = headers.get('Range');
        calls.push({ url: String(url), range, auth: headers.get('Authorization'), credentials: init.credentials });
        const m = range && !options.noRanges ? /^bytes=(\d+)-(\d+)$/.exec(range) : null;
        if (!m) return new Response(file.slice(), { status: 200, headers: { 'Content-Length': String(size) } });
        const start = Number(m[1]), end = Math.min(Number(m[2]), size - 1);
        const answer = {};
        if (!options.hideContentRange) answer['Content-Range'] = options.wrongRange ? `bytes 0-${end - start}/${size}` : `bytes ${start}-${end}/${size}`;
        return new Response(file.slice(start, options.short ? end : end + 1), { status: 206, headers: answer });
    };
    return { calls, file };
}

test('a URL above 1 MB on a server with ranges is read by ranges: one probe byte, nothing else', async () => {
    const saved = globalThis.fetch;
    try {
        const { calls } = rangeServer(3 * MB);
        const opened = await _internals.openUrl('https://files.example/big.pdf', { headers: { Authorization: 'Bearer t' }, withCredentials: true }, null);
        assert.equal(opened.range.length, 3 * MB);
        assert.equal(opened.bytes, undefined);
        assert.deepEqual(calls.map(c => [c.range, c.auth, c.credentials]), [['bytes=0-0', 'Bearer t', 'include']]);
    } finally {
        globalThis.fetch = saved;
    }
});

test('a small file, a server without ranges, a hidden Content-Range, rangeRequests: false and blob: URLs are read whole', async () => {
    const saved = globalThis.fetch;
    try {
        let server = rangeServer(MB);
        assert.equal((await _internals.openUrl('https://files.example/small.pdf', {}, null)).bytes.byteLength, MB);
        assert.deepEqual(server.calls.map(c => c.range), ['bytes=0-0', null]);
        server = rangeServer(3 * MB, { noRanges: true });
        assert.equal((await _internals.openUrl('https://files.example/a.pdf', {}, null)).bytes.byteLength, 3 * MB);
        assert.deepEqual(server.calls.map(c => c.range), ['bytes=0-0']);   // the 200 answer is the whole file
        server = rangeServer(3 * MB, { hideContentRange: true });
        assert.equal((await _internals.openUrl('https://files.example/a.pdf', {}, null)).bytes.byteLength, 3 * MB);
        assert.deepEqual(server.calls.map(c => c.range), ['bytes=0-0', null]);
        server = rangeServer(3 * MB);
        assert.equal((await _internals.openUrl('https://files.example/a.pdf', { rangeRequests: false }, null)).bytes.byteLength, 3 * MB);
        assert.deepEqual(server.calls.map(c => c.range), [null]);
        server = rangeServer(3 * MB);
        assert.equal((await _internals.openUrl('blob:https://host.example/0f1e', {}, null)).bytes.byteLength, 3 * MB);
        assert.deepEqual(server.calls.map(c => c.range), [null]);
    } finally {
        globalThis.fetch = saved;
    }
});

test('a file above 512 MB is refused from its Content-Range, before any of it is read', async () => {
    const saved = globalThis.fetch;
    try {
        const calls = [];
        globalThis.fetch = async (url, init) => {
            calls.push(new Headers(init.headers).get('Range'));
            return new Response(new Uint8Array(1), { status: 206, headers: { 'Content-Range': `bytes 0-0/${513 * MB}` } });
        };
        await rejectsWith(_internals.openUrl('https://files.example/huge.pdf', {}, null), ErrorCode.TOO_LARGE);
        assert.deepEqual(calls, ['bytes=0-0']);
    } finally {
        globalThis.fetch = saved;
    }
});

test('a range is exactly the bytes asked for, or fails', async () => {
    const saved = globalThis.fetch;
    const signal = new AbortController().signal;
    try {
        let server = rangeServer(3 * MB);
        const file = { init: { url: new URL('https://files.example/a.pdf'), headers: { Authorization: 'Bearer t' }, credentials: 'same-origin' }, length: 3 * MB };
        const data = new Uint8Array(await _internals.fetchRange(file, 100, 116, signal));
        assert.deepEqual(data, server.file.slice(100, 116));
        assert.deepEqual([server.calls[0].range, server.calls[0].auth], ['bytes=100-115', 'Bearer t']);
        for (const [start, end] of [[-1, 5], [5, 5], [0, 3 * MB + 1], [0, 4 * MB + 1], [0.5, 2]]) {
            await rejectsWith(_internals.fetchRange(file, start, end, signal), ErrorCode.INVALID_ARGUMENT);
        }
        rangeServer(3 * MB, { wrongRange: true });
        await rejectsWith(_internals.fetchRange(file, 100, 116, signal), ErrorCode.HTTP_ERROR);
        rangeServer(3 * MB, { short: true });
        await rejectsWith(_internals.fetchRange(file, 100, 116, signal), ErrorCode.HTTP_ERROR);
        rangeServer(3 * MB, { noRanges: true });
        await rejectsWith(_internals.fetchRange(file, 100, 116, signal), ErrorCode.HTTP_ERROR);
        globalThis.fetch = async () => { throw new TypeError('network'); };
        await rejectsWith(_internals.fetchRange(file, 100, 116, signal), ErrorCode.NETWORK_ERROR);
    } finally {
        globalThis.fetch = saved;
    }
});

test('a document read by ranges: the worker asks for bytes, the engine fetches them from the URL, and page sizes follow', () => withBrowser(async () => {
    const { calls, file } = rangeServer(3 * MB);
    const engine = createEngine({ baseUrl: BASE });
    const doc = await engine.open('https://files.example/big.pdf', { headers: { Authorization: 'Bearer t' } });
    const worker = FakeWorker.last;
    assert.deepEqual(worker.posted.find(m => m.op === 'docOpenRanged').length, 3 * MB);
    assert.equal(worker.posted.some(m => m.op === 'docOpen'), false);
    const reply = worker.ranges[0];
    assert.equal(reply.ok, true);
    assert.deepEqual(new Uint8Array(reply.data), file.slice(3 * MB - 16));
    assert.deepEqual(calls.map(c => [c.url, c.range, c.auth]), [
        ['https://files.example/big.pdf', 'bytes=0-0', 'Bearer t'],
        ['https://files.example/big.pdf', `bytes=${3 * MB - 16}-${3 * MB - 1}`, 'Bearer t'],
    ]);
    // Page 2 not read yet: the first page's size; once drawn, its own.
    assert.deepEqual(doc.pageSize(1), { width: 595.28, height: 841.89 });
    await doc.renderPage(1, new FakeCanvas(), 1);
    assert.deepEqual(doc.pageSize(1), { width: 792, height: 612 });
    assert.equal(doc.pages[1].rotation, 90);
    // Closed: a range asked for later is refused at once, without a request.
    doc.dispose();
    const before = calls.length;
    worker.onmessage({ data: { op: 'fetchRange', file: reply.file, requestId: 2, start: 0, end: 16 } });
    await new Promise(r => setTimeout(r, 0));
    assert.equal(calls.length, before);
    assert.deepEqual([worker.ranges[1].ok, worker.ranges[1].code], [false, ErrorCode.CLOSED]);
    engine.dispose();
}));

test('a range that fails during a ranged open fails the open with its code', () => withBrowser(async () => {
    rangeServer(3 * MB);
    const saved = globalThis.fetch;
    globalThis.fetch = async (url, init) => new Headers(init.headers).get('Range') === 'bytes=0-0'
        ? saved(url, init) : new Response(null, { status: 503 });
    const engine = createEngine({ baseUrl: BASE });
    await rejectsWith(engine.open('https://files.example/big.pdf'), ErrorCode.NETWORK_ERROR);
    const reply = FakeWorker.last.ranges[0];
    assert.deepEqual([reply.ok, reply.code], [false, ErrorCode.HTTP_ERROR]);
    assert.equal(engine._files.size, 0);
    await rejectsWith(engine.open('https://files.example/big.pdf', { rangeRequests: 'yes' }), ErrorCode.INVALID_ARGUMENT);
    engine.dispose();
}));
