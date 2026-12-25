// End-to-end tests of the embed SDK in a real browser: a host page on one origin embeds the
// published viewer from another origin, through pdfviewer-embed.js, and drives the public API as
// a customer's page would (docs/sdk/index.md). Nothing is mocked: the viewer is the Blazor app,
// its engine is the WebAssembly build, and every call crosses the iframe by postMessage.
//
//   dotnet publish src/PdfViewer.Web -c Release -o publish/web
//   VIEWER_ROOT=publish/web/wwwroot node --test tests/sdk/e2e/*.e2e.mjs
//
// BROWSER picks chromium (default), firefox or webkit (Safari's engine). RENDER_IN_WORKER=true opens
// every view that does not say otherwise with renderInWorker.
//
// Needs the playwright package (and the browser). Without VIEWER_ROOT the tests are skipped.
// The PDFs are written by docs/sdk/examples/sample-pdf.js in the host page, apart from one small
// encrypted file written for these tests (LOCKED_PDF). No third-party PDF is committed.
import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { createServer } from 'node:http';
import { readFileSync, existsSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { resolve } from 'node:path';
import { deflateSync } from 'node:zlib';

const repo = fileURLToPath(new URL('../../../', import.meta.url));
const viewerRoot = process.env.VIEWER_ROOT ? resolve(process.env.VIEWER_ROOT) : null;
const skip = !viewerRoot ? 'VIEWER_ROOT is not set (the published viewer\'s wwwroot)'
    : !existsSync(resolve(viewerRoot, 'pdfviewer-embed.js')) ? `no pdfviewer-embed.js in ${viewerRoot}` : false;

const browserName = process.env.BROWSER || 'chromium';
const renderInWorker = process.env.RENDER_IN_WORKER === 'true';

// The viewer's first start compiles .NET for WebAssembly: allow it time on a slow runner.
const OPEN_TIMEOUT = 120_000;

let viewerServer, hostServer, browser, viewerOrigin, hostOrigin;

/** A free port on 127.0.0.1. */
function freePort() {
    return new Promise((res, rej) => {
        const s = createServer();
        s.listen(0, '127.0.0.1', () => { const { port } = s.address(); s.close(() => res(port)); });
        s.on('error', rej);
    });
}

/** The host page: the SDK from the viewer's origin (so the viewer is its default place) and the sample PDFs. */
function hostPage() {
    return `<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>SDK e2e host</title>
<style>html, body { margin: 0 } #viewer { width: 900px; height: 700px }</style></head>
<body><div id="viewer"></div><div id="other"></div>
<script src="${viewerOrigin}/pdfviewer-embed.js"></script>
<script src="/sample-pdf.js"></script>
<script>
  // Every event the page hears, for the tests to read.
  window.events = [];
  window.makeView = (options, listen) => {
    const view = new PdfViewer.View({ divId: 'viewer', ${renderInWorker ? 'renderInWorker: true, ' : ''}...options });
    view.registerCallback(PdfViewer.View.Enum.CallbackType.EVENT_LISTENER, e => window.events.push(e));
    return view;
  };
</script></body></html>`;
}

before(async () => {
    if (skip) return;
    const viewerPort = await freePort();
    viewerOrigin = `http://127.0.0.1:${viewerPort}`;
    viewerServer = spawn(process.execPath, [resolve(repo, 'eng/webdemo/serve.mjs'), viewerRoot, '--port', String(viewerPort)], { stdio: ['ignore', 'pipe', 'inherit'] });
    await new Promise((res, rej) => {
        viewerServer.stdout.on('data', d => { if (String(d).includes('Serving')) res(); });
        viewerServer.on('exit', code => rej(new Error(`the viewer server stopped (${code})`)));
    });

    // The host on another origin: localhost and 127.0.0.1 differ, so the iframe sandbox isolates the viewer.
    const samples = readFileSync(resolve(repo, 'docs/sdk/examples/sample-pdf.js'));
    hostServer = createServer((req, res) => {
        const path = new URL(req.url, 'http://localhost').pathname;
        if (path === '/' || path === '/index.html') { res.writeHead(200, { 'Content-Type': 'text/html' }); res.end(hostPage()); }
        else if (path === '/sample-pdf.js') { res.writeHead(200, { 'Content-Type': 'text/javascript' }); res.end(samples); }
        else if (path === '/not-a-pdf.pdf') { res.writeHead(200, { 'Content-Type': 'application/pdf' }); res.end('This is plain text, not a PDF file.\n'.repeat(20)); }
        else if (path === '/images.pdf') { res.writeHead(200, { 'Content-Type': 'application/pdf' }); res.end(IMAGES_PDF); }
        else if (path === '/big.pdf') serveRanges(req, res, BIG_PDF);
        // Answers the probe, then refuses every other range.
        else if (path === '/big-refused.pdf') {
            if (req.headers.range && req.headers.range !== 'bytes=0-0') { res.writeHead(503, { 'Access-Control-Allow-Origin': '*' }); res.end(); }
            else serveRanges(req, res, BIG_PDF, []);
        }
        else { res.writeHead(404); res.end(); }
    });
    const hostPort = await freePort();
    await new Promise(res => hostServer.listen(hostPort, '127.0.0.1', res));
    hostOrigin = `http://localhost:${hostPort}`;

    const require = createRequire(import.meta.url);
    const type = require('playwright')[browserName];
    assert.ok(type?.launch, `BROWSER is chromium, firefox or webkit, not ${browserName}`);
    browser = await type.launch();
    console.log(`${browserName} ${browser.version()} on ${process.platform}${renderInWorker ? ', pages drawn in the worker' : ''}`);
});

after(async () => {
    await browser?.close();
    hostServer?.close();
    viewerServer?.kill();
});

// A 3.2 MB PDF for range loading, written here: three pages of text, then 3 MB of filler (an
// object no page uses) before the cross-reference table. A ranged open reads the end of the file
// and the pages, never the filler.
const BIG_PDF = (() => {
    const filler = 'x'.repeat(3 * 1024 * 1024);
    const page = (n, w, h) => `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${w} ${h}] /Resources << /Font << /F1 3 0 R >> >> /Contents ${n} 0 R >>`;
    const text = t => { const c = `BT /F1 24 Tf 72 ${500} Td (${t}) Tj ET`; return `<< /Length ${c.length} >>\nstream\n${c}\nendstream`; };
    const objects = [
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [4 0 R 6 0 R 9 0 R] /Count 3 >>',
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
        page(5, 612, 792), text('Range page one'),
        page(7, 792, 612), text('Range page two'),
        `<< /Length ${filler.length} >>\nstream\n${filler}\nendstream`,
        page(10, 612, 792), text('Range page three'),
    ];
    let out = '%PDF-1.7\n';
    const offsets = [];
    objects.forEach((o, i) => { offsets.push(out.length); out += `${i + 1} 0 obj\n${o}\nendobj\n`; });
    const xref = out.length;
    out += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n` + offsets.map(o => String(o).padStart(10, '0') + ' 00000 n \n').join('');
    out += `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`;
    return Buffer.from(out, 'latin1');
})();

// Two pages with one image each, written here. Page 1: 16,897 x 3,242 RGB in one colour, 164 MB of
// samples (over the limit for a decoded stream, under the pixel limits): drawn at half its size.
// Page 2: 20,000 x 20,000, over the pixel limits: left out.
const IMAGES_PDF = (() => {
    const row = Buffer.alloc(16897 * 3);
    for (let i = 0; i < row.length; i += 3) { row[i] = 40; row[i + 1] = 90; row[i + 2] = 160; }
    const samples = deflateSync(Buffer.concat(Array(3242).fill(row)), { level: 1 });
    const image = (w, h, space, data) => Buffer.concat([
        Buffer.from(`<< /Type /XObject /Subtype /Image /Width ${w} /Height ${h} /ColorSpace /${space} /BitsPerComponent 8 /Filter /FlateDecode /Length ${data.length} >>\nstream\n`),
        data, Buffer.from('\nendstream')]);
    const page = n => `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 400] /Resources << /XObject << /Im ${n} 0 R >> >> /Contents 5 0 R >>`;
    const content = 'q 500 0 0 300 50 50 cm /Im Do Q';
    const objects = ['<< /Type /Catalog /Pages 2 0 R >>', '<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>', page(6), page(7),
        `<< /Length ${content.length} >>\nstream\n${content}\nendstream`,
        image(16897, 3242, 'DeviceRGB', samples), image(20000, 20000, 'DeviceGray', deflateSync(Buffer.alloc(64)))];
    const parts = [Buffer.from('%PDF-1.7\n')], offsets = [];
    let length = parts[0].length;
    const add = b => { parts.push(b); length += b.length; };
    objects.forEach((o, i) => { offsets.push(length); add(Buffer.concat([Buffer.from(`${i + 1} 0 obj\n`), Buffer.from(o), Buffer.from('\nendobj\n')])); });
    const xref = length;
    add(Buffer.from(`xref\n0 ${objects.length + 1}\n0000000000 65535 f \n` + offsets.map(o => String(o).padStart(10, '0') + ' 00000 n \n').join('')
        + `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`));
    return Buffer.concat(parts);
})();

/** The ranges of BIG_PDF served so far ('whole' for a request without Range). */
const servedRanges = [];

/** Serves `data` with single-range support and CORS (Content-Range exposed), as a file server on another origin would; `log` gets each range. */
function serveRanges(req, res, data, log = servedRanges) {
    const cors = { 'Access-Control-Allow-Origin': '*', 'Access-Control-Expose-Headers': 'Content-Range, Content-Length', 'Access-Control-Allow-Headers': 'Range' };
    if (req.method === 'OPTIONS') { res.writeHead(204, cors); res.end(); return; }
    const m = /^bytes=(\d+)-(\d+)$/.exec(req.headers.range ?? '');
    if (!m) {
        log.push('whole');
        res.writeHead(200, { ...cors, 'Content-Type': 'application/pdf', 'Content-Length': data.length, 'Accept-Ranges': 'bytes' });
        res.end(data);
        return;
    }
    const start = Number(m[1]), end = Math.min(Number(m[2]), data.length - 1);
    log.push([start, end + 1]);
    res.writeHead(206, { ...cors, 'Content-Type': 'application/pdf', 'Content-Range': `bytes ${start}-${end}/${data.length}`, 'Content-Length': end - start + 1 });
    res.end(data.subarray(start, end + 1));
}

/** A fresh host page; `fn` runs in it. Console errors of the page are collected for the test to check. */
async function withPage(fn) {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', e => {
        // Not an error of the viewer: Blazor's start-up reads window.frameElement, which is null for a
        // host page on another origin, and WebKit also writes this line to the console, which Playwright
        // reports as a page error.
        if (browserName === 'webkit' && /Blocked a frame with origin "http:.*127\.0\.0\.1:\d+" from accessing a frame with origin "http:\/\/localhost:\d+"\./.test(String(e))) return;
        errors.push(String(e));
    });
    try {
        await page.goto(hostOrigin + '/');
        await page.waitForFunction(() => !!window.PdfViewer && !!window.PdfViewer.View && typeof window.samplePdf === 'function');
        return await fn(page, errors);
    } finally {
        await page.close();
    }
}

/**
 * A one-page PDF ("Locked report"), written for this test: encrypted with the standard security
 * handler (RC4, 40-bit key, revision 2), user password 'open sesame', and printing taken out of
 * its permissions (/P -8). Kept as base64 rather than built here, because building it means the
 * MD5 of a password that revision 2 calls for. Not a third-party file.
 */
const LOCKED_PDF = [
    'JVBERi0xLjQKMSAwIG9iago8PCAvVHlwZSAvQ2F0YWxvZyAvUGFnZXMgMiAwIFIgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1R5',
    'cGUgL1BhZ2VzIC9LaWRzIFszIDAgUl0gL0NvdW50IDEgPj4KZW5kb2JqCjMgMCBvYmoKPDwgL1R5cGUgL1BhZ2UgL1BhcmVu',
    'dCAyIDAgUiAvTWVkaWFCb3ggWzAgMCA2MTIgNzkyXSAvUmVzb3VyY2VzIDw8IC9Gb250IDw8IC9GMSA0IDAgUiA+PiA+PiAv',
    'Q29udGVudHMgNSAwIFIgPj4KZW5kb2JqCjQgMCBvYmoKPDwgL1R5cGUgL0ZvbnQgL1N1YnR5cGUgL1R5cGUxIC9CYXNlRm9u',
    'dCAvSGVsdmV0aWNhID4+CmVuZG9iago1IDAgb2JqCjw8IC9MZW5ndGggNDUgPj4Kc3RyZWFtCgn6hzAlYPa/9tJBRKyC4NnS',
    'zFzzAFDe2Nkc5dd3RW6TxKjsqfySZXMpXu7WlQplbmRzdHJlYW0KZW5kb2JqCjYgMCBvYmoKPDwgL0ZpbHRlciAvU3RhbmRh',
    'cmQgL1YgMSAvUiAyIC9PIDxkNjg0ZTEzZDU5NTA4NGRhMzFjMGJjNGFiNjFkYjM3ZDc0Y2I5Mzg4MzA0YTVhNWUwZGNiMzQ3',
    'MWY1YTYwMjgzPiAvVSA8OGVkMWNiMTgzY2FlYzk3ZDA2NmFjYzNkNGUyYWJhZjlhYzM3ZTRiNTEzMjBmYTM4MmU5M2EzMjk0',
    'ZTE4ZTJjOT4gL1AgLTggPj4KZW5kb2JqCnhyZWYKMCA3CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAwOSAwMDAwMCBu',
    'IAowMDAwMDAwMDU4IDAwMDAwIG4gCjAwMDAwMDAxMTUgMDAwMDAgbiAKMDAwMDAwMDI0MSAwMDAwMCBuIAowMDAwMDAwMzEx',
    'IDAwMDAwIG4gCjAwMDAwMDA0MDYgMDAwMDAgbiAKdHJhaWxlcgo8PCAvU2l6ZSA3IC9Sb290IDEgMCBSIC9FbmNyeXB0IDYg',
    'MCBSIC9JRCBbPDVhNWE1YTVhNWE1YTVhNWE1YTVhNWE1YTVhNWE1YTVhPiA8NWE1YTVhNWE1YTVhNWE1YTVhNWE1YTVhNWE1',
    'YTVhNWE+XSA+PgpzdGFydHhyZWYKNjAxCiUlRU9GCg==',
].join('');

/** Runs `body`, the source of an async function body written in this file, in the host page. */
const run = (page, body) => page.evaluate(`(async () => { ${body} })()`);

test('SIZED_CONTAINER: opens a file, fires the open events, and the APIs answer', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        const result = await run(page, `
            const view = makeView({});
            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'report.pdf', id: 'r1' } },
                { embedMode: 'SIZED_CONTAINER' });
            const apis = await viewer.getAPIs();
            const meta = await apis.getPDFMetadata();
            // The first render reports page 1; moving before it lands would race it.
            for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
            const first = await apis.getCurrentPage();
            await apis.gotoLocation(3);
            // PAGE_VIEW follows the scroll; wait for it.
            for (let i = 0; i < 100 && await apis.getCurrentPage() !== 3; i++) await new Promise(r => setTimeout(r, 50));
            const third = await apis.getCurrentPage();
            const zoom = await apis.getZoomAPIs().setZoomLevel(1.5);
            const limits = await apis.getZoomAPIs().getZoomLimits();
            const selected = await apis.getSelectedContent();
            const frames = document.querySelectorAll('#viewer iframe').length;
            return { meta, first, third, zoom, limits, selected, frames };
        `);
        assert.equal(result.frames, 1);
        assert.equal(result.meta.numPages, 5);
        assert.equal(result.meta.fileName, 'report.pdf');
        assert.equal(result.meta.id, 'r1');
        assert.equal(result.first, 1);
        assert.equal(result.third, 3);
        assert.equal(result.zoom, 1.5);
        assert.deepEqual(result.limits, { minZoom: 0.1, maxZoom: 8 });
        assert.deepEqual(result.selected, { type: 'text', data: '' });

        await page.waitForFunction(() => window.events.some(e => e.type === 'APP_RENDERING_DONE'), null, { timeout: OPEN_TIMEOUT });
        const events = await page.evaluate(() => window.events);
        const open = events.find(e => e.type === 'DOCUMENT_OPEN');
        assert.deepEqual(open.data, { fileName: 'report.pdf', numPages: 5 });
        assert.ok(events.some(e => e.type === 'PAGE_VIEW' && e.data.pageNumber === 3), 'PAGE_VIEW 3');
        assert.ok(events.some(e => e.type === 'ZOOM_CHANGE' && e.data.zoom === 1.5), 'ZOOM_CHANGE 1.5');
        const done = events.find(e => e.type === 'APP_RENDERING_DONE');
        assert.equal(done.data.pageNumber, 1);
        assert.deepEqual(errors, []);
    });
});

test('search: needs enableSearchAPIs, then finds every match and steps through them', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        const result = await run(page, `
            const view = makeView({});
            const off = await view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'SIZED_CONTAINER' });
            let notEnabled = null;
            try { await (await off.getAPIs()).search('invoice'); } catch (e) { notEnabled = e.code; }

            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'SIZED_CONTAINER', enableSearchAPIs: true });
            const apis = await viewer.getAPIs();
            const search = await apis.search('invoice');
            const done = await new Promise(resolve => search.onResultsUpdate(r => { if (r.status === 'COMPLETED') resolve(r); }));
            await search.next();
            let stale = null;
            await search.clear();
            try { await search.next(); } catch (e) { stale = e.code; }
            // The first viewer object belongs to the document that was replaced.
            let replaced = null;
            try { await (await off.getAPIs()).getCurrentPage(); } catch (e) { replaced = e.code; }
            return { notEnabled, done, stale, replaced };
        `);
        assert.equal(result.notEnabled, 'NOT_ENABLED');
        assert.equal(result.done.status, 'COMPLETED');
        assert.ok(result.done.totalResults >= 2, `totalResults ${result.done.totalResults}`);
        assert.equal(result.stale, 'SEARCH_ENDED');
        assert.equal(result.replaced, 'NO_DOCUMENT');
        const searched = await page.evaluate(() => window.events.filter(e => e.type === 'TEXT_SEARCH').map(e => e.data.searchedText));
        assert.ok(searched.includes('invoice'));
    });
});

test('annotation manager: add, read, update, export and delete through the viewer', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        const result = await run(page, `
            const view = makeView({});
            const plain = await view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'SIZED_CONTAINER' });
            let notEnabled = null;
            try { await plain.getAnnotationManager(); } catch (e) { notEnabled = e.code; }

            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { id: 'doc-1' } },
                { embedMode: 'SIZED_CONTAINER', enableAnnotationAPIs: true });
            const manager = await viewer.getAnnotationManager();
            const heard = [];
            manager.registerEventListener(e => heard.push(e.type));
            const [note] = await manager.addAnnotations([{
                type: 'Annotation', motivation: 'commenting', bodyValue: 'Check this',
                target: { selector: { node: { index: 0 }, subtype: 'square', boundingBox: [72, 600, 216, 680], strokeColor: '#E5484D' } },
            }]);
            const [reply] = await manager.addAnnotations([{ type: 'Annotation', motivation: 'replying', bodyValue: 'Agreed.', target: note.id }]);
            const listed = await manager.getAnnotations();
            const updated = await manager.updateAnnotation({ ...note, bodyValue: 'Checked' });
            const xfdf = await manager.exportXfdf();
            let invalid = null;
            try { await manager.addAnnotations([{ type: 'Annotation', target: { selector: { node: { index: 99 }, subtype: 'square', boundingBox: [0, 0, 10, 10] } } }]); } catch (e) { invalid = e.code; }
            const deleted = await manager.deleteAnnotations({});
            const after = await manager.getAnnotations();
            return { notEnabled, note, reply, listed, updated, xfdf, invalid, deleted, after, heard };
        `);
        assert.equal(result.notEnabled, 'NOT_ENABLED');
        assert.ok(result.note.id && result.note.created && result.note.modified, 'id and dates are filled in');
        assert.equal(result.note.target.source, 'doc-1');
        assert.equal(result.reply.target, result.note.id);
        assert.equal(result.listed.length, 2);
        assert.equal(result.updated.bodyValue, 'Checked');
        assert.match(result.xfdf, /<xfdf[\s>]/);
        assert.match(result.xfdf, /Checked/);
        assert.equal(result.invalid, 'INVALID_ARGUMENT');
        assert.equal(result.deleted.length, 2, 'the reply is deleted with its parent');
        assert.deepEqual(result.after, []);
        assert.deepEqual(result.heard, ['ANNOTATION_COUNT'], 'a new manager hears the count; its own calls fire no events');
    });
});

test('0.9 handles: a stamp is resized and turned, and points move, with the mouse and with the keyboard', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        await run(page, `
            window.view = makeView({});
            window.viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'SIZED_CONTAINER', enableAnnotationAPIs: true, defaultViewMode: 'FIT_PAGE' });
            window.manager = await viewer.getAnnotationManager();
            const at = (subtype, boundingBox, more) => ({ type: 'Annotation', motivation: 'commenting', bodyValue: '', target: { selector: { node: { index: 0 }, subtype, boundingBox, ...more } } });
            const [stamp] = await manager.addAnnotations([at('stamp', [200, 400, 360, 440], { stampName: 'Approved' })]);
            const [line] = await manager.addAnnotations([at('line', [100, 200, 300, 200], { vertices: [100, 200, 300, 200], strokeWidth: 2 })]);
            window.ids = { stamp: stamp.id, line: line.id };
        `);
        const frame = page.frameLocator('#viewer iframe');
        const read = id => run(page, `return (await manager.getAnnotations()).find(a => a.id === ids.${id}).target.selector;`);
        const until = async (id, ok, message) => {
            const end = Date.now() + 15_000;
            for (;;) {
                const s = await read(id);
                if (ok(s)) return s;
                if (Date.now() > end) assert.fail(`${message}: ${JSON.stringify(s)}`);
                await new Promise(r => setTimeout(r, 100));
            }
        };
        const size = s => [s.boundingBox[2] - s.boundingBox[0], s.boundingBox[3] - s.boundingBox[1]];
        const drag = async (locator, dx, dy) => {
            const b = await locator.boundingBox();
            const [x, y] = [b.x + b.width / 2, b.y + b.height / 2];
            await page.mouse.move(x, y);
            await page.mouse.down();
            await page.mouse.move(x + dx / 2, y + dy / 2, { steps: 3 });
            await page.mouse.move(x + dx, y + dy, { steps: 3 });
            await page.mouse.up();
        };

        // Reached and selected with the keyboard: its handles then follow it in the tab order.
        const hit = frame.getByRole('button', { name: /^Approved|stamp/i }).and(frame.locator('.annot-hit'));
        await hit.focus();
        await page.keyboard.press('Enter');
        const corner = frame.locator('.stamp-handle[data-corner="2"]');
        await corner.waitFor();
        await page.keyboard.press('Tab');
        assert.equal(await frame.locator('.stamp-handle[data-corner="0"]').evaluate(e => e === document.activeElement), true, 'Tab goes on to the first handle');

        await drag(corner, 40, 10);
        const larger = await until('stamp', s => size(s)[0] > 170, 'the corner makes the stamp larger');
        assert.ok(Math.abs(size(larger)[0] / size(larger)[1] - 4) < 0.05, 'in its own shape');
        assert.ok(Math.abs(larger.boundingBox[0] - 200) < 0.1 && Math.abs(larger.boundingBox[3] - 440) < 0.1, 'the opposite corner stays');

        // The keys of one go are one change; Escape gives them up.
        await corner.focus();
        await page.keyboard.press('Shift+ArrowLeft');
        await page.keyboard.press('Shift+ArrowLeft');
        const smaller = await until('stamp', s => size(s)[0] < size(larger)[0] - 10, 'Left makes it smaller');
        await corner.focus();
        await page.keyboard.press('Shift+ArrowRight');
        await page.keyboard.press('Escape');
        await new Promise(r => setTimeout(r, 900));
        assert.deepEqual(await read('stamp'), smaller, 'Escape puts it back');

        const turn = frame.getByRole('slider', { name: 'Turn the stamp' });
        await turn.focus();
        for (let i = 0; i < 9; i++) await page.keyboard.press('Shift+ArrowRight');
        await until('stamp', s => size(s)[1] > size(s)[0] * 3, 'nine steps of ten degrees stand it on its end');
        await frame.locator('.stamp-handle.turn[aria-valuenow="90"]').waitFor();
        await page.keyboard.press('Control+z');
        await until('stamp', s => JSON.stringify(s) === JSON.stringify(smaller), 'one undo takes the whole turn back');

        // The end of a line, by key and by mouse.
        await frame.locator(`.annot-hit[data-annot="${await run(page, 'return ids.line;')}"]`).focus();
        await page.keyboard.press('Space');
        const point = frame.locator('.vertex-handle[data-index="1"]');
        await point.focus();
        await page.keyboard.press('Shift+ArrowUp');
        const raised = await until('line', s => s.vertices[3] > 205, 'the key raises the point');
        assert.deepEqual(raised.vertices.slice(0, 2), [100, 200], 'only that point');
        await drag(point, 30, 0);
        await until('line', s => s.vertices[2] > raised.vertices[2] + 10, 'and the mouse moves it');
        assert.deepEqual(errors, []);
    });
});

test('0.9 accessibility: a page\'s text is there for a screen reader, tools work from the keyboard and without dragging', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        await run(page, `
            window.view = makeView({});
            window.viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'FULL_WINDOW', enableAnnotationAPIs: true, enableTextEditing: true, defaultViewMode: 'FIT_PAGE' });
            window.manager = await viewer.getAnnotationManager();
        `);
        const frame = page.locator('iframe').first().contentFrame();
        const list = () => run(page, 'return (await manager.getAnnotations()).map(a => a.target.selector);');
        const until = async (read, ok, message) => {
            const end = Date.now() + 15_000;
            for (;;) {
                const s = await read();
                if (ok(s)) return s;
                if (Date.now() > end) assert.fail(`${message}: ${JSON.stringify(s)}`);
                await new Promise(r => setTimeout(r, 100));
            }
        };
        const pages = frame.locator('#pages');

        // The text of the page in view, and the picture of it out of the way.
        const text = frame.locator('#page-1 .page-text');
        await text.waitFor({ state: 'attached' });
        const words = await text.textContent();
        assert.ok(words.trim().length > 20, 'the page has its text');
        assert.equal(await frame.locator('#page-1 canvas').getAttribute('aria-hidden'), 'true');

        // A letter is a shortcut on the pages only.
        await frame.getByRole('button', { name: 'Zoom in' }).focus();
        await page.keyboard.press('i');
        await new Promise(r => setTimeout(r, 200));
        assert.equal(await frame.getByRole('button', { name: 'Night pages' }).getAttribute('aria-pressed'), 'false');
        await pages.focus();
        await page.keyboard.press('i');
        await frame.locator('button[aria-label="Night pages"][aria-pressed="true"]').waitFor();
        await page.keyboard.press('i');

        // Enter uses a tool; the arrow keys then move what it made.
        await frame.getByRole('button', { name: 'Draw a rectangle' }).click();
        await pages.focus();
        await page.keyboard.press('Enter');
        const [made] = await until(list, l => l.length === 1, 'Enter draws a rectangle');
        assert.equal(made.subtype, 'square');
        await frame.locator('.annot-hit.selected:focus').waitFor();
        await page.keyboard.press('Shift+ArrowRight');
        const [moved] = await until(list, l => l[0].boundingBox[0] > made.boundingBox[0] + 2, 'the arrow key moves it');

        // Move without dragging: the button, then a click on the new place.
        await frame.getByRole('button', { name: 'Move the annotation' }).click();
        const box = await frame.locator('#page-1').boundingBox();
        await page.mouse.click(box.x + box.width / 4, box.y + box.height / 4);
        const centre = b => [(b[0] + b[2]) / 2 / 612, 1 - (b[1] + b[3]) / 2 / 792];
        const [put] = await until(list, l => l[0].boundingBox[0] < moved.boundingBox[0] - 20, 'the click puts it down');
        assert.ok(Math.abs(centre(put.boundingBox)[0] - 0.25) < 0.03 && Math.abs(centre(put.boundingBox)[1] - 0.25) < 0.03, JSON.stringify(put.boundingBox));

        // A shape by two clicks.
        await frame.getByRole('button', { name: 'Draw a line' }).click();
        await page.mouse.click(box.x + box.width * 0.3, box.y + box.height * 0.6);
        await page.mouse.move(box.x + box.width * 0.5, box.y + box.height * 0.6);
        await page.mouse.click(box.x + box.width * 0.6, box.y + box.height * 0.6);
        await until(list, l => l.length === 2, 'two clicks draw a line');

        // A search match is marked from the keyboard.
        await page.keyboard.press('Control+f');
        await page.keyboard.type(/[A-Za-z]{4,}/.exec(words)[0]);
        await page.keyboard.press('Enter');
        await frame.locator('.hit.current').first().waitFor({ state: 'attached' });
        await frame.getByRole('button', { name: 'Highlight text' }).click();
        await pages.focus();
        await page.keyboard.press('Enter');
        await until(list, l => l.some(a => a.subtype === 'highlight'), 'Enter marks the match');

        // A paragraph is edited from the keyboard; the focus is then on the pages again.
        await frame.getByRole('button', { name: 'Edit text' }).first().click();
        const paragraph = frame.locator('#page-1 .para-hit[data-para]').first();
        await paragraph.focus({ timeout: 30_000 });
        await page.keyboard.press('Enter');
        await frame.getByRole('button', { name: 'Done' }).waitFor();
        await page.waitForTimeout(500);
        await page.keyboard.type('Edited ');
        await page.keyboard.press('Control+Enter');
        await page.waitForFunction(() => window.events.some(e => e.type === 'TEXT_EDITED'), null, { timeout: 30_000 });
        await frame.locator('#pages:focus').waitFor();
        await until(() => text.textContent().catch(() => ''), t => t.includes('Edited'), 'the text for a screen reader follows the edit');
        assert.deepEqual(errors, []);
    });
});

test('SAVE_API: Ctrl+S in the viewer hands the page the PDF with the changes', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        await run(page, `
            const view = makeView({});
            window.saves = [];
            view.registerCallback(PdfViewer.View.Enum.CallbackType.SAVE_API, async (metaData, content, options) => {
                const head = new TextDecoder().decode(new Uint8Array(content, 0, 5));
                window.saves.push({ metaData, head, size: content.byteLength, reason: options.reason });
                return { code: PdfViewer.View.Enum.ApiResponseCode.SUCCESS, data: { metaData } };
            });
            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'report.pdf', id: 'r1' } },
                { embedMode: 'SIZED_CONTAINER', enableAnnotationAPIs: true });
            const manager = await viewer.getAnnotationManager();
            await manager.addAnnotations([{ type: 'Annotation', motivation: 'commenting', bodyValue: 'Saved note',
                target: { selector: { node: { index: 0 }, subtype: 'note', boundingBox: [72, 700, 92, 720] } } }]);
        `);
        const frame = page.frameLocator('#viewer iframe');
        await frame.locator('body').click({ position: { x: 450, y: 400 } });
        await page.keyboard.press('Control+s');
        await page.waitForFunction(() => window.saves.length > 0, null, { timeout: 60_000 });
        const [save] = await page.evaluate(() => window.saves);
        assert.equal(save.head, '%PDF-');
        assert.equal(save.metaData.fileName, 'report.pdf');
        assert.equal(save.metaData.id, 'r1');
        assert.equal(save.reason, 'shortcut');
        assert.ok(save.size > 1000);
    });
});

test('IN_LINE: the frame grows to the height of the document', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        await run(page, `await makeView({}).previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'IN_LINE' });`);
        // Five Letter pages are far taller than the frame's first 480 px.
        await page.waitForFunction(() => document.querySelector('#viewer iframe').getBoundingClientRect().height > 2000, null, { timeout: 30_000 });
    });
});

test('LIGHT_BOX: covers the page, Escape closes it, and the viewer object is then closed', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        await run(page, `window.viewer = await makeView({}).previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'box.pdf' } },
            { embedMode: 'LIGHT_BOX', exitPDFViewerType: 'RETURN' });`);
        const box = page.locator('.pdfviewer-lightbox');
        await assert.doesNotReject(box.waitFor({ state: 'visible' }));
        assert.equal(await box.getAttribute('aria-label'), 'box.pdf');
        assert.equal(await box.locator('button').textContent(), 'Return');
        assert.equal(await page.locator('#viewer iframe').count(), 0, 'the light box is not in the container');
        await page.locator('.pdfviewer-lightbox button').focus();
        await page.keyboard.press('Escape');
        await box.waitFor({ state: 'detached' });
        const code = await run(page, `try { await (await viewer.getAPIs()).getCurrentPage(); return null; } catch (e) { return e.code; }`);
        assert.equal(code, 'NO_DOCUMENT');
    });
});

test('FULL_WINDOW: opens with the full viewer, and destroy() removes it', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        const pages = await run(page, `
            window.view = makeView({});
            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() } });
            return (await (await viewer.getAPIs()).getPDFMetadata()).numPages;
        `);
        assert.equal(pages, 5);
        await run(page, `view.destroy();`);
        assert.equal(await page.locator('#viewer iframe').count(), 0);
    });
});

test('errors: a missing file and a file that is not a PDF reject with their codes and fire PREVIEW_ERROR', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        const codes = await run(page, `
            const view = makeView({});
            const codeOf = p => p.then(() => null, e => e instanceof PdfViewer.PdfViewerError ? e.code : 'not a PdfViewerError');
            const missing = await codeOf(view.previewFile({ content: { location: { url: '/missing.pdf' } } }, { embedMode: 'SIZED_CONTAINER' }));
            const notPdf = await codeOf(view.previewFile({ content: { location: { url: '/not-a-pdf.pdf' } } }, { embedMode: 'SIZED_CONTAINER' }));
            const badMode = await codeOf(view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'POPUP' }));
            return { missing, notPdf, badMode };
        `);
        assert.deepEqual(codes, { missing: 'FILE_NOT_FOUND', notPdf: 'NOT_A_PDF', badMode: 'INVALID_ARGUMENT' });
        const errors = await page.evaluate(() => window.events.filter(e => e.type === 'PREVIEW_ERROR').map(e => e.data));
        assert.deepEqual(errors.map(e => e.code), ['FILE_NOT_FOUND', 'NOT_A_PDF', 'INVALID_ARGUMENT']);
        // The trace tells how far each came; the second reached the viewer. It names no file.
        for (const { trace } of errors) assert.deepEqual(Object.keys(trace).sort(), ['longestStallMs', 'pageHidden', 'steps', 'totalMs']);
        assert.ok(!errors[0].trace.steps.some(s => s.step === 'file-ready'));
        assert.ok(errors[1].trace.steps.some(s => s.step === 'sent-to-viewer'), JSON.stringify(errors[1].trace));
        assert.ok(!JSON.stringify(errors.map(e => e.trace)).includes('.pdf'));
    });
});

test('forms: the viewer fills and calculates, and read-only access turns the tools off', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async page => {
        const result = await run(page, `
            const view = makeView({});
            const viewer = await view.previewFile({ content: { arrayBuffer: sampleFormPdf() }, metaData: { hasReadOnlyAccess: true } },
                { embedMode: 'SIZED_CONTAINER', enableAnnotationAPIs: true });
            const manager = await viewer.getAnnotationManager();
            let readOnly = null;
            try { await manager.addAnnotations([{ type: 'Annotation', target: { selector: { node: { index: 0 }, subtype: 'square', boundingBox: [72, 72, 144, 144] } } }]); }
            catch (e) { readOnly = e.code; }
            return { readOnly, pages: (await (await viewer.getAPIs()).getPDFMetadata()).numPages };
        `);
        assert.equal(result.readOnly, 'NOT_ALLOWED');
        assert.equal(result.pages, 1);
    });
});

test('0.6 APIs: page zoom, bookmarks, attachments, and turning text selection off and on', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        const result = await run(page, `
            const view = makeView({});
            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'SIZED_CONTAINER' });
            const apis = await viewer.getAPIs();
            for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
            const codeOf = p => p.then(() => 'resolved', e => e.code);
            window.apis = apis;

            await apis.getZoomAPIs().setZoomLevel(1.25);
            const zoom = await apis.getPageZoom(1);
            const badZoom = await codeOf(apis.getPageZoom(99));

            const bookmarkApis = await apis.getBookmarkAPIs();
            const bookmarks = await bookmarkApis.getBookmarks();
            const opened = await bookmarkApis.openBookmark(3);
            for (let i = 0; i < 100 && await apis.getCurrentPage() !== 3; i++) await new Promise(r => setTimeout(r, 50));
            const page3 = await apis.getCurrentPage();
            const missing = await bookmarkApis.openBookmark(99);

            const attachmentApis = await apis.getAttachmentAPIs();
            const attachments = await attachmentApis.getAttachments();
            const modifiedIsDate = attachments[0]?.modified instanceof Date;
            const { buffer } = await attachmentApis.getAttachmentBuffer('sales.csv');
            const isInt8 = buffer instanceof Int8Array;
            const csv = new TextDecoder().decode(buffer);
            const noFile = await codeOf(attachmentApis.getAttachmentBuffer('nope.csv'));
            return { zoom, badZoom, bookmarks, opened, page3, missing,
                attachments: attachments.map(a => ({ name: a.name, description: a.description, mimeType: a.mimeType, size: a.size })),
                modifiedIsDate, isInt8, csv, noFile };
        `);
        assert.equal(result.zoom, 1.25);
        assert.equal(result.badZoom, 'INVALID_ARGUMENT');
        assert.deepEqual(result.bookmarks.map(b => [b.id, b.pageNumber]), [[1, 1], [2, 2], [3, 3], [4, 4], [5, 5]]);
        assert.equal(result.bookmarks[0].title, 'Quarterly report');
        assert.equal(result.bookmarks[4].title, 'Appendix');
        assert.ok(result.bookmarks.every(b => Array.isArray(b.children)));
        assert.equal(result.opened, true);
        assert.equal(result.page3, 3);
        assert.equal(result.missing, false);
        assert.deepEqual(result.attachments, [{ name: 'sales.csv', description: 'Sales by region', mimeType: 'text/csv', size: 40 }]);
        assert.equal(result.modifiedIsDate, true);
        assert.equal(result.isInt8, true);
        assert.equal(result.csv, 'region,total\nnorth,1240000\nsouth,980000\n');
        assert.equal(result.noFile, 'INVALID_ARGUMENT');

        // Ctrl+A in the viewer selects the page's text, unless the page turned text selection off.
        const selectAll = async () => {
            await page.locator('#viewer iframe').focus();
            await page.frameLocator('#viewer iframe').locator('body').press('Control+a');
            return run(page, `
                for (let i = 0; i < 40; i++) {
                    const s = await apis.getSelectedContent();
                    if (s.data) return s.data;
                    await new Promise(r => setTimeout(r, 50));
                }
                return '';
            `);
        };
        assert.ok((await selectAll()).length > 0, 'Ctrl+A selects text');
        assert.equal(await run(page, `await apis.clearPageSelection(3); return (await apis.getSelectedContent()).data;`), '');
        assert.equal(await run(page, `await apis.enableTextSelection(false); return (await apis.getSelectedContent()).data;`), '');
        assert.equal(await selectAll(), '', 'no selection while it is off');
        const badFlag = await run(page, `return apis.enableTextSelection('yes').then(() => 'resolved', e => e.code);`);
        assert.equal(badFlag, 'INVALID_ARGUMENT');
        await run(page, `await apis.enableTextSelection(true);`);
        assert.ok((await selectAll()).length > 0, 'Ctrl+A selects text again');
        assert.deepEqual(errors, []);
    });
});

test('0.6 events: viewer life, file preview events, links, bookmarks and annotation modes', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        await run(page, `
            window.preview = [];
            window.heard = [];
            window.view = makeView({});
            view.registerCallback(PdfViewer.View.Enum.CallbackType.EVENT_LISTENER, e => preview.push(e), { enableFilePreviewEvents: true });
            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'report.pdf' } },
                { embedMode: 'FULL_WINDOW', enableAnnotationAPIs: true });   // the annotation tools show in full window
            const manager = await viewer.getAnnotationManager();
            manager.registerEventListener(e => heard.push(e));
            for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
        `);
        const frame = page.frameLocator('#viewer iframe');
        const waitFor = (list, type) => page.waitForFunction(([l, t]) => window[l].some(e => e.type === t), [list, type], { timeout: 10_000 });

        await waitFor('heard', 'ANNOTATION_COUNT');
        await frame.locator('#page-1').click({ position: { x: 300, y: 120 } });
        await waitFor('preview', 'PREVIEW_PAGE_CLICK');
        await frame.locator('.link-hit').first().click();
        await waitFor('events', 'HYPERLINK_OPEN');
        await frame.locator('#link-cancel').click();
        await frame.getByRole('button', { name: 'Highlight text' }).click();
        await waitFor('heard', 'ANNOTATION_MODE_STARTED');
        await frame.getByRole('button', { name: 'Highlight text' }).click();
        await waitFor('heard', 'ANNOTATION_MODE_ENDED');
        await frame.locator('.outline-entry', { hasText: 'Costs' }).click();
        await waitFor('events', 'BOOKMARK_ITEM_CLICK');
        await page.waitForFunction(() => window.preview.some(e => e.type === 'CURRENT_ACTIVE_PAGE' && e.data.pageNumber === 3), null, { timeout: 10_000 });
        // The pages in view follow in the frame after the jump; destroy() before it would end the events.
        await page.waitForFunction(() => window.preview.some(e => e.type === 'PAGES_IN_VIEW_CHANGE' && e.data.startPage.pageNumber <= 3 && e.data.endPage.pageNumber >= 3), null, { timeout: 10_000 });
        await run(page, `view.destroy();`);
        await waitFor('events', 'PDF_VIEWER_CLOSE');

        const { events, preview, heard } = await page.evaluate(() => ({ events: window.events, preview: window.preview, heard: window.heard }));
        const types = events.map(e => e.type);
        const order = ['PDF_VIEWER_OPEN', 'PDF_VIEWER_READY', 'APP_RENDERING_START', 'DOCUMENT_OPEN', 'APP_RENDERING_DONE'].map(t => types.indexOf(t));
        assert.ok(order.every((at, i) => at >= 0 && (i === 0 || at > order[i - 1])), `life events in order: ${types.join(', ')}`);
        assert.deepEqual(events.find(e => e.type === 'PDF_VIEWER_OPEN').data, { fileName: 'report.pdf' });
        assert.equal(types.at(-1), 'PDF_VIEWER_CLOSE');

        // File preview events go only to the listener that asked for them.
        const filePreview = new Set(['PREVIEW_PAGE_CLICK', 'PAGES_IN_VIEW_CHANGE', 'CURRENT_ACTIVE_PAGE']);
        assert.ok(!types.some(t => filePreview.has(t)), 'no file preview events without enableFilePreviewEvents');
        assert.deepEqual(preview.find(e => e.type === 'PREVIEW_PAGE_CLICK').data, { pageNumber: 1 });
        const inView = preview.filter(e => e.type === 'PAGES_IN_VIEW_CHANGE');
        assert.ok(inView.length > 0, 'PAGES_IN_VIEW_CHANGE');
        assert.equal(inView[0].data.startPage.pageNumber, 1);
        assert.ok(inView[0].data.startPage.fractionVisible > 0 && inView[0].data.startPage.fractionVisible <= 1);
        assert.ok(inView.some(e => e.data.startPage.pageNumber <= 3 && e.data.endPage.pageNumber >= 3), 'page 3 comes into view');

        const link = events.find(e => e.type === 'HYPERLINK_OPEN').data;
        assert.equal(link.type, 'external');
        assert.equal(link.pageNumber, 1);
        assert.equal(link.url, 'https://example.com/');
        assert.equal(link.x, 72);
        assert.equal(link.y, 277);
        assert.deepEqual(events.find(e => e.type === 'BOOKMARK_ITEM_CLICK').data, { title: 'Costs', fileName: 'report.pdf' });

        assert.deepEqual(heard.map(e => [e.type, e.data.count ?? e.data.mode]),
            [['ANNOTATION_COUNT', 0], ['ANNOTATION_MODE_STARTED', 'highlight'], ['ANNOTATION_MODE_ENDED', 'highlight']]);
        assert.deepEqual(errors, []);
    });
});

test('0.6 callbacks: the user profile names the author, STATUS_API tells the reader, and the page drives annotation mode', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        await run(page, `
            window.heard = [];
            window.view = makeView({});
            const Enum = PdfViewer.View.Enum;
            view.registerCallback(Enum.CallbackType.GET_USER_PROFILE_API, async () => ({
                code: Enum.ApiResponseCode.SUCCESS, data: { userProfile: { name: 'Ada Lovelace', email: 'ada@example.com' } },
            }));
            window.statusMeta = [];
            view.registerCallback(Enum.CallbackType.STATUS_API, async (metaData) => (statusMeta.push(metaData), {
                code: Enum.ApiResponseCode.FILE_MODIFIED, data: { modifiedBy: { name: 'Grace' } },
            }), { filePollFrequency: 1 });
            view.registerCallback(Enum.CallbackType.SAVE_API, async (metaData) => ({ code: Enum.ApiResponseCode.SUCCESS, data: { metaData } }));
            const viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() } },
                { embedMode: 'FULL_WINDOW', enableAnnotationAPIs: true, defaultViewMode: 'SINGLE_PAGE' });
            window.manager = await viewer.getAnnotationManager();
            manager.registerEventListener(e => heard.push(e));
            for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
        `);
        const frame = page.frameLocator('#viewer iframe');
        const save = frame.getByRole('button', { name: 'Save', exact: true });
        assert.equal(await save.count(), 0, 'no Save button before there is something to save');

        const bad = await run(page, `return manager.startAnnotationMode('eraser').then(() => 'resolved', e => e.code);`);
        assert.equal(bad, 'INVALID_ARGUMENT');
        await run(page, `await manager.startAnnotationMode('shape', { defaultColor: '#FF0000' });`);
        const box = await frame.locator('#page-1').boundingBox();
        await page.mouse.move(box.x + 100, box.y + 100);
        await page.mouse.down();
        await page.mouse.move(box.x + 200, box.y + 160, { steps: 5 });
        await page.mouse.up();
        await page.waitForFunction(() => window.heard.some(e => e.type === 'ANNOTATION_ADDED'), null, { timeout: 10_000 });
        await save.waitFor({ timeout: 10_000 });
        await run(page, `await manager.endAnnotationMode();`);
        await page.waitForFunction(() => window.heard.some(e => e.type === 'ANNOTATION_MODE_ENDED'), null, { timeout: 10_000 });

        // STATUS_API said FILE_MODIFIED: the reader is told who changed the file.
        await frame.getByText('Grace changed this file after you opened it', { exact: false }).waitFor({ timeout: 10_000 });
        // It was asked about this file, and only once: FILE_MODIFIED stops the polling without keepPolling.
        await new Promise(r => setTimeout(r, 1500));
        assert.deepEqual(await run(page, 'return statusMeta;'), [{ fileName: 'document.pdf' }]);

        const after = await run(page, `
            const heardBefore = heard.length;
            await manager.removeAnnotationsFromPDF();
            return { left: (await manager.getAnnotations()).length, newEvents: heard.slice(heardBefore).map(e => e.type) };
        `);
        assert.equal(after.left, 0);
        assert.ok(!after.newEvents.includes('ANNOTATION_DELETED'), 'removeAnnotationsFromPDF fires no ANNOTATION_DELETED');

        const heard = await page.evaluate(() => window.heard);
        const added = heard.find(e => e.type === 'ANNOTATION_ADDED').data;
        assert.equal(added.creator.name, 'Ada Lovelace');
        assert.equal(added.target.selector.subtype, 'square');
        assert.equal(String(added.target.selector.strokeColor).toUpperCase(), '#FF0000');
        assert.deepEqual(heard.filter(e => e.type.startsWith('ANNOTATION_MODE')).map(e => [e.type, e.data.mode]),
            [['ANNOTATION_MODE_STARTED', 'square'], ['ANNOTATION_MODE_ENDED', 'square']]);
        assert.deepEqual(errors, []);
    });
});

test('0.7 forms: the page reads and sets fields, resets them, and moves form data out and in; the reader\'s changes are heard', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        await run(page, `
            window.view = makeView({});
            window.viewer = await view.previewFile({ content: { arrayBuffer: sampleFormPdf() }, metaData: { fileName: 'order.pdf' } },
                { embedMode: 'FULL_WINDOW' });
            window.forms = (await viewer.getAPIs()).getFormAPIs();
            for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
        `);
        const fields = await run(page, 'return forms.getFields();');
        assert.deepEqual(fields.map(f => f.name), ['name', 'email', 'subscribe', 'plan', 'country', 'qty', 'price', 'total']);
        const byName = Object.fromEntries(fields.map(f => [f.name, f]));
        assert.deepEqual([byName.plan.type, byName.plan.value, byName.plan.states], ['radio', 'Basic', ['Basic', 'Pro']]);
        assert.deepEqual(byName.country.options.map(o => o.value), ['FR', 'IN', 'US']);
        assert.equal(byName.subscribe.value, 'Off');
        assert.equal(byName.name.tooltip, 'Your name');

        // Values set from the page are written, and the total is calculated from them.
        const set = await run(page, `return forms.setFieldValues({ qty: '3', price: '2.5', plan: 'Pro', country: 'US', subscribe: 'Yes' });`);
        assert.deepEqual(set.changed.sort(), ['country', 'plan', 'price', 'qty', 'subscribe']);
        const after = Object.fromEntries((await run(page, 'return forms.getFields();')).map(f => [f.name, f.value]));
        assert.equal(Number(after.total), 7.5);
        assert.deepEqual([after.plan, after.country, after.subscribe], ['Pro', 'US', 'Yes']);

        // All or none: a value a field does not take, or a field the form does not have, changes nothing.
        const refused = await run(page, `
            const codes = [];
            for (const values of [{ name: 'Ada', country: 'DE' }, { name: 'Ada', nope: 'x' }])
                codes.push(await forms.setFieldValues(values).then(() => 'resolved', e => e.code));
            return { codes, name: (await forms.getFields()).find(f => f.name === 'name').value };
        `);
        assert.deepEqual(refused, { codes: ['INVALID_ARGUMENT', 'INVALID_ARGUMENT'], name: '' });

        // The form data out, as JSON, XFDF and FDF.
        const out = await run(page, `
            const json = JSON.parse(await forms.exportFormData('json'));
            const xfdf = await forms.exportFormData();
            const fdf = await forms.exportFormData('fdf');
            return { country: json.country, plan: json.plan, xfdf: xfdf.includes('<xfdf') && xfdf.includes('order.pdf'),
                     fdf: new TextDecoder().decode(new Uint8Array(fdf, 0, 4)), bad: await forms.exportFormData('pdf').then(() => 'resolved', e => e.code) };
        `);
        assert.deepEqual(out, { country: 'US', plan: 'Pro', xfdf: true, fdf: '%FDF', bad: 'INVALID_ARGUMENT' });

        // Back to the defaults, then form data in: what the form lacks or refuses is skipped and listed.
        const reset = await run(page, `return forms.resetForm(['plan', 'subscribe']);`);
        assert.deepEqual(reset.changed.sort(), ['plan', 'subscribe']);
        const imported = await run(page, `return forms.importFormData(JSON.stringify({ name: 'Grace', nope: 'x', country: 'DE' }));`);
        assert.deepEqual(imported, { changed: ['name'], unknownFields: ['nope'], refusedFields: ['country'] });
        const fdfBack = await run(page, `
            const fdf = await forms.exportFormData('fdf');
            await forms.setFieldValues({ name: 'Someone else' });
            await forms.importFormData(new Blob([fdf]));
            return (await forms.getFields()).find(f => f.name === 'name').value;
        `);
        assert.equal(fdfBack, 'Grace');
        assert.ok(!(await run(page, 'return events.map(e => e.type);')).includes('FORM_FIELD_VALUE_CHANGED'), 'the page\'s own calls fire no field events');

        // The reader types into a field: the page hears of it.
        const frame = page.frameLocator('#viewer iframe');
        const email = frame.getByLabel('E-mail address');
        await email.fill('lin@example.com');
        await email.press('Tab');
        await page.waitForFunction(() => window.events.some(e => e.type === 'FORM_FIELD_VALUE_CHANGED'), null, { timeout: 10_000 });
        const heard = await run(page, `return events.filter(e => e.type === 'FORM_FIELD_VALUE_CHANGED').map(e => e.data);`);
        assert.deepEqual(heard, [{ name: 'email', value: 'lin@example.com' }]);

        // Opened read-only, the form cannot be changed from the page either.
        const readOnly = await run(page, `
            const ro = await view.previewFile({ content: { arrayBuffer: sampleFormPdf() }, metaData: { hasReadOnlyAccess: true } }, { embedMode: 'FULL_WINDOW' });
            const f = (await ro.getAPIs()).getFormAPIs();
            return { set: await f.setFieldValues({ name: 'x' }).then(() => 'resolved', e => e.code), count: (await f.getFields()).length };
        `);
        assert.deepEqual(readOnly, { set: 'NOT_ALLOWED', count: 8 });
        assert.deepEqual(errors, []);
    });
});

test('0.8 commands: undo and redo, download, theme and night pages, the side panel, search with match case, and a password from the page', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        await run(page, `
            window.view = makeView({});
            window.viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'report.pdf' } },
                { embedMode: 'FULL_WINDOW', enableAnnotationAPIs: true, enableSearchAPIs: true, showBookmarks: false });
            window.apis = await viewer.getAPIs();
            for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
        `);

        // Undo and redo what the page added, as the toolbar's buttons would.
        const undo = await run(page, `
            const manager = await viewer.getAnnotationManager();
            await manager.addAnnotations([{ type: 'Annotation', motivation: 'commenting', bodyValue: 'Check',
                target: { selector: { node: { index: 0 }, subtype: 'note', boundingBox: [72, 600, 92, 620] } } }]);
            const undone = await apis.undo();
            const afterUndo = (await manager.getAnnotations()).length;
            const redone = await apis.redo();
            return { undone, afterUndo, redone, afterRedo: (await manager.getAnnotations()).length };
        `);
        assert.deepEqual(undo, { undone: { canUndo: false, canRedo: true }, afterUndo: 0, redone: { canUndo: true, canRedo: false }, afterRedo: 1 });

        // The theme and night pages change after the file is open.
        const frame = page.frameLocator('#viewer iframe');
        await run(page, `await apis.setTheme('dark'); await apis.setNightMode(true);`);
        assert.equal(await frame.locator('html').getAttribute('data-theme'), 'dark');
        assert.equal(await frame.getByRole('button', { name: 'Night pages' }).first().getAttribute('aria-pressed'), 'true');
        await run(page, `await apis.setNightMode(false);`);
        assert.equal(await frame.getByRole('button', { name: 'Night pages' }).first().getAttribute('aria-pressed'), 'false');

        // The side panel: thumbnails opened from the page, then closed; bookmarks are hidden by the config.
        const panel = await run(page, `
            await apis.openSidePanel('thumbnails');
            const hidden = await apis.openSidePanel('bookmarks').then(() => 'resolved', e => e.code);
            return { hidden, bad: await apis.openSidePanel('comments').then(() => 'resolved', e => e.code) };
        `);
        assert.deepEqual(panel, { hidden: 'NOT_ENABLED', bad: 'INVALID_ARGUMENT' });
        await frame.locator('#panel-thumbnails').waitFor({ state: 'visible', timeout: 10_000 });
        await run(page, `await apis.closeSidePanel();`);
        await frame.locator('aside.sidebar').waitFor({ state: 'hidden', timeout: 10_000 });

        // Search with match case finds only the same letters.
        const counts = await run(page, `
            const count = async (term, options) => {
                const search = await apis.search(term, options);
                return (await new Promise(resolve => search.onResultsUpdate(r => { if (r.status === 'COMPLETED') resolve(r); }))).totalResults;
            };
            return { any: await count('INVOICE'), matchCase: await count('INVOICE', { matchCase: true }) };
        `);
        assert.ok(counts.any >= 2, `totalResults ${counts.any}`);
        assert.equal(counts.matchCase, 0);

        // download() saves the PDF as the Download button does.
        const [download] = await Promise.all([page.waitForEvent('download', { timeout: 30_000 }), run(page, `await apis.download();`)]);
        assert.equal(download.suggestedFilename(), 'report.pdf');
        assert.ok((await run(page, 'return events.map(e => e.type);')).includes('DOCUMENT_DOWNLOAD'));

        // A password given by the page opens an encrypted file without asking the reader; a wrong one rejects.
        const locked = await run(page, `
            const bytes = b64 => Uint8Array.from(atob(b64), c => c.charCodeAt(0)).buffer;
            const wrong = await view.previewFile({ content: { arrayBuffer: bytes('${LOCKED_PDF}') }, metaData: { password: 'nope' } },
                { embedMode: 'SIZED_CONTAINER' }).then(() => 'resolved', e => e.code);
            const opened = await view.previewFile({ content: { arrayBuffer: bytes('${LOCKED_PDF}') }, metaData: { fileName: 'locked.pdf', password: 'open sesame' } },
                { embedMode: 'SIZED_CONTAINER' });
            const a = await opened.getAPIs();
            return { wrong, pages: (await a.getPDFMetadata()).numPages, print: await a.print().then(() => 'resolved', e => e.code),
                     panel: await a.openSidePanel().then(() => 'resolved', e => e.code) };
        `);
        assert.deepEqual(locked, { wrong: 'WRONG_PASSWORD', pages: 1, print: 'NOT_ALLOWED', panel: 'NOT_ALLOWED' });
        assert.equal(await frame.locator('#password-input').count(), 0, 'the reader is not asked for the password');
        assert.deepEqual(errors, []);
    });
});

test('0.8 text editing and toolbar tools: the page turns Edit text on, hears each edit, and picks the tools', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        await run(page, `
            window.view = makeView({});
            window.viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'report.pdf' } },
                { embedMode: 'FULL_WINDOW', enableTextEditing: true, annotationTools: ['note', 'shape'] });
            window.apis = await viewer.getAPIs();
            for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
        `);
        const frame = page.frameLocator('#viewer iframe');

        // Only the tools the page chose, and the select button.
        const toolbar = frame.getByRole('toolbar', { name: 'Comment and markup tools' });
        assert.equal(await toolbar.getByRole('button', { name: 'Add a note' }).count(), 1);
        assert.equal(await toolbar.getByRole('button', { name: 'Draw a rectangle' }).count(), 1);
        assert.equal(await toolbar.getByRole('button', { name: 'Select text and annotations' }).count(), 1);
        assert.equal(await toolbar.getByRole('button', { name: 'Draw', exact: true }).count(), 0);
        assert.equal(await toolbar.getByRole('button', { name: 'Highlight text' }).count(), 0);

        // The reader edits a paragraph: the page hears of it (the page number, never the text).
        await frame.getByRole('button', { name: 'Edit text' }).first().click();
        const paragraph = frame.locator('#page-1 .para-hit[data-para]').first();
        await paragraph.waitFor({ state: 'attached', timeout: 30_000 });
        await paragraph.dblclick({ force: true });
        await page.waitForTimeout(500);
        await page.keyboard.press('End');
        await page.keyboard.type(' (edited)');
        await page.keyboard.press('Control+Enter');
        await page.waitForFunction(() => window.events.some(e => e.type === 'TEXT_EDITED'), null, { timeout: 30_000 });

        // undo() from the page takes the text edit back while Edit text is on.
        const undone = await run(page, `
            const state = await apis.undo();
            for (let i = 0; i < 200 && events.filter(e => e.type === 'TEXT_EDITED').length < 2; i++) await new Promise(r => setTimeout(r, 50));
            return { state, heard: events.filter(e => e.type === 'TEXT_EDITED').map(e => e.data) };
        `);
        assert.deepEqual(undone.heard, [{ action: 'edit', pageNumber: 1 }, { action: 'undo', pageNumber: null }]);
        assert.deepEqual(undone.state, { canUndo: false, canRedo: true });

        // Without the key, there is no Edit text button; a tool the toolbar lacks is refused by the config check.
        const off = await run(page, `
            await view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'FULL_WINDOW' });
            return view.previewFile({ content: { arrayBuffer: samplePdf() } }, { embedMode: 'FULL_WINDOW', annotationTools: ['eraser'] })
                .then(() => 'resolved', e => e.code);
        `);
        assert.equal(off, 'INVALID_ARGUMENT');
        assert.equal(await frame.getByRole('button', { name: 'Edit text' }).count(), 0);
        assert.deepEqual(errors, []);
    });
});

test('0.8 headless engine: text with its positions, and search, in the real worker', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    // On the viewer's origin, so the engine starts its worker directly (the test server sends no CORS headers).
    const page = await browser.newPage({ bypassCSP: true });
    const errors = [];
    page.on('pageerror', e => errors.push(String(e)));
    try {
        await page.goto(viewerOrigin + '/pdfviewer-embed.js');
        await page.addScriptTag({ content: readFileSync(resolve(repo, 'docs/sdk/examples/sample-pdf.js'), 'utf8') });
        const result = await page.evaluate(async () => {
            const { createEngine } = await import('/pdfviewer-engine.mjs');
            const engine = createEngine();
            const doc = await engine.open(window.samplePdf());
            const lines = await doc.textItems(0);
            const size = doc.pageSize(0);
            const progress = [];
            const hits = await doc.search('invoice', { onProgress: done => progress.push(done) });
            const exact = await doc.search('INVOICE', { matchCase: true });
            const out = { pageCount: doc.pageCount, size, lines, hits, exact: exact.length, progress };
            engine.dispose();
            return out;
        });
        assert.ok(result.lines.length >= 3, `lines ${result.lines.length}`);
        const title = result.lines[0];
        // The title is drawn at 72 pt from the left, its baseline 700 pt from the bottom of a 792 pt page.
        assert.ok(Math.abs(title.x - 72) < 2, `x ${title.x}`);
        assert.ok(title.y > 50 && title.y < 92 && title.y + title.height > 88, `y ${title.y}, height ${title.height}`);
        assert.equal(title.angle, 0);
        for (const l of result.lines) assert.ok(l.x >= 0 && l.y >= 0 && l.x + l.width <= result.size.width + 1 && l.y + l.height <= result.size.height + 1, JSON.stringify(l));
        assert.ok(result.hits.length >= 2, `hits ${result.hits.length}`);
        for (const h of result.hits) {
            assert.equal(h.match.toLowerCase(), 'invoice');
            assert.ok(h.pageIndex >= 0 && h.pageIndex < result.pageCount);
            assert.ok(h.rects.length >= 1 && h.rects[0].width > 0 && h.rects[0].height > 0);
        }
        assert.equal(result.exact, 0);
        assert.deepEqual(result.progress, Array.from({ length: result.pageCount }, (_, i) => i + 1));
        assert.deepEqual(errors, []);
    } finally {
        await page.close();
    }
});

test('0.8 headless engine: a large file on another origin is read by ranges in the real worker', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    const page = await browser.newPage({ bypassCSP: true });
    const errors = [];
    page.on('pageerror', e => errors.push(String(e)));
    servedRanges.length = 0;
    try {
        await page.goto(viewerOrigin + '/pdfviewer-embed.js');
        const result = await page.evaluate(async url => {
            const { createEngine } = await import('/pdfviewer-engine.mjs');
            const engine = createEngine();
            const doc = await engine.open(url);
            const opened = { pageCount: doc.pageCount, first: doc.pageSize(0) };
            const canvas = document.createElement('canvas');
            const drawn = await doc.renderPage(1, canvas, 1);
            const second = doc.pageSize(1);
            const lines = (await doc.textItems(2)).map(l => l.text);
            window.ranged = { engine, doc };
            const refused = await engine.open(url.replace('big.pdf', 'big-refused.pdf')).then(() => 'opened', e => e.code);
            return { opened, drawn, second, lines, refused };
        }, hostOrigin + '/big.pdf');
        const size = BIG_PDF.length;
        // Three pages drawn or read, and not the filler: well under half the file.
        const partial = servedRanges.reduce((n, [start, end]) => n + end - start, 0);
        assert.ok(partial < size / 2, `${partial} of ${size} bytes before the text was asked for`);
        result.text = await page.evaluate(async () => {
            const { engine, doc } = window.ranged;
            const text = await doc.textContent(0);   // reads the rest of the file first
            doc.dispose();
            engine.dispose();
            return text;
        });
        assert.equal(result.opened.pageCount, 3);
        assert.deepEqual(result.opened.first, { width: 612, height: 792 });
        assert.deepEqual([result.drawn.width, result.drawn.height], [792, 612]);
        assert.deepEqual(result.second, { width: 792, height: 612 });
        assert.deepEqual(result.lines, ['Range page three']);
        assert.equal(result.refused, 'NETWORK_ERROR');
        assert.match(result.text, /Range page one/);
        // Ranges only, never a request for the whole file; the filler only once the whole document is read.
        assert.ok(servedRanges.length >= 2 && servedRanges.every(r => Array.isArray(r)), JSON.stringify(servedRanges.slice(0, 20)));
        assert.deepEqual(servedRanges[0], [0, 1]);
        for (const [start, end] of servedRanges) assert.ok(end - start <= 4 * 1024 * 1024 && end <= size);
        assert.deepEqual(errors, []);
    } finally {
        await page.close();
    }
});

test('0.9 locale: the viewer speaks the reader\'s language, and English when it does not have it', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        const read = [];
        page.on('request', r => { if (r.url().includes('/locale/')) read.push(new URL(r.url()).pathname); });
        const frame = page.frameLocator('#viewer iframe');
        const open = locale => run(page, `
            window.view = makeView({ locale: ${JSON.stringify(locale)} });
            window.viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'a.pdf' } }, { embedMode: 'FULL_WINDOW' });
        `);
        const lang = () => frame.locator('html').getAttribute('lang');

        await open('de-AT');
        await frame.getByRole('button', { name: 'Nächste Seite', exact: true }).first().waitFor();
        assert.equal(await lang(), 'de');
        assert.deepEqual(read, ['/locale/de.json']);
        await frame.getByRole('button', { name: 'Notiz hinzufügen' }).click();
        await frame.getByText('Klicken Sie, wo die Notiz stehen soll.').first().waitFor({ state: 'attached' });

        await open('ja');
        await frame.getByRole('button', { name: '次のページ', exact: true }).first().waitFor();
        assert.equal(await lang(), 'ja');

        // A language the viewer does not have, and English: English, with nothing read for it.
        read.length = 0;
        for (const locale of ['xx-YY', 'en-GB']) {
            await open(locale);
            await frame.getByRole('button', { name: 'Next page', exact: true }).first().waitFor();
            assert.equal(await lang(), 'en');
        }
        assert.deepEqual(read, []);
        assert.deepEqual(errors, []);
    });
});

test('Enter works in the find box and in the password dialog of the sandboxed viewer', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    await withPage(async (page, errors) => {
        const messages = [];
        page.on('console', m => messages.push(m.text()));
        await run(page, `
            window.view = makeView({});
            window.viewer = await view.previewFile({ content: { arrayBuffer: samplePdf() }, metaData: { fileName: 'report.pdf' } }, { embedMode: 'SIZED_CONTAINER' });
        `);
        assert.ok(!(await page.locator('#viewer iframe').getAttribute('sandbox')).includes('allow-forms'));
        const frame = page.frameLocator('#viewer iframe');
        await frame.locator('#search-input').press('Control+f');
        const box = frame.locator('#search-input');
        await box.fill('page');
        await box.press('Enter');
        const status = frame.locator('#search-status');
        const text = async pattern => {
            for (let i = 0; i < 200; i++) { const t = (await status.textContent()).trim(); if (pattern.test(t)) return t; await page.waitForTimeout(50); }
            assert.fail(`${pattern} not reached: ${await status.textContent()}`);
        };
        await text(/^1 of [2-9]/);
        await box.press('Enter');
        await text(/^2 of /);
        await box.press('Shift+Enter');
        await text(/^1 of /);

        // The reader types the password: a wrong one first, then the right one, each with Enter.
        await run(page, `
            const bytes = Uint8Array.from(atob('${LOCKED_PDF}'), c => c.charCodeAt(0)).buffer;
            window.opening = view.previewFile({ content: { arrayBuffer: bytes }, metaData: { fileName: 'locked.pdf' } }, { embedMode: 'SIZED_CONTAINER' });
        `);
        const password = frame.locator('#password-input');
        await password.fill('nope');
        await password.press('Enter');
        await frame.locator('.dialog p').filter({ hasText: /does not open/ }).waitFor({ timeout: 30_000 });
        await password.fill('open sesame');
        await password.press('Enter');
        const pages = await run(page, `return (await (await (await opening).getAPIs()).getPDFMetadata()).numPages;`);
        assert.equal(pages, 1);
        assert.deepEqual(messages.filter(m => /form submission/i.test(m)), []);
        assert.deepEqual(errors, []);
    });
});

for (const renderInWorker of [false, true])
    test(`a very large image is drawn, and one over the limits is reported (renderInWorker ${renderInWorker})`, { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
        await withPage(async (page, errors) => {
            await run(page, `
                window.view = makeView({ renderInWorker: ${renderInWorker} });
                window.viewer = await view.previewFile({ content: { location: { url: '/images.pdf' } }, metaData: { fileName: 'images.pdf' } }, { embedMode: 'SIZED_CONTAINER' });
                for (let i = 0; i < 1200 && !events.some(e => e.type === 'APP_RENDERING_DONE'); i++) await new Promise(r => setTimeout(r, 50));
            `);
            // The middle of page 1 has the image's colour.
            const canvas = page.frameLocator('#viewer iframe').locator('canvas').first();
            const middle = await canvas.evaluate(async c => {
                for (let i = 0; i < 400; i++) {
                    const [r, g, b, a] = c.getContext('2d').getImageData(c.width >> 1, c.height >> 1, 1, 1).data;
                    if (a === 255 && r < 250) return [r, g, b];
                    await new Promise(done => setTimeout(done, 50));
                }
                return null;
            });
            assert.ok(middle && Math.abs(middle[0] - 40) < 3 && Math.abs(middle[1] - 90) < 3 && Math.abs(middle[2] - 160) < 3, String(middle));

            await run(page, `await (await viewer.getAPIs()).gotoLocation(2);`);
            await page.waitForFunction(() => window.events.some(e => e.type === 'PAGE_CONTENT_MISSING'), null, { timeout: 60_000 });
            const missing = await page.evaluate(() => window.events.filter(e => e.type === 'PAGE_CONTENT_MISSING').map(e => e.data));
            assert.deepEqual(missing, [{ pageNumber: 2, imagesNotDrawn: 1, textNotDrawn: 0 }]);
            assert.deepEqual(errors, []);
        });
    });

test('a viewer on the page\'s own origin gives one warning about the shared thread, unless renderInWorker is set', { skip, timeout: OPEN_TIMEOUT * 2 }, async () => {
    const page = await browser.newPage({ bypassCSP: true });
    try {
        const warnings = [];
        page.on('console', m => { if (m.type() === 'warning' && m.text().includes('renderInWorker')) warnings.push(m.text()); });
        await page.goto(viewerOrigin + '/pdfviewer-embed.js');
        await page.setContent('<div id="viewer" style="width:900px;height:700px"></div>');
        await page.addScriptTag({ url: viewerOrigin + '/pdfviewer-embed.js' });
        await page.addScriptTag({ content: readFileSync(resolve(repo, 'docs/sdk/examples/sample-pdf.js'), 'utf8') });
        const open = options => page.evaluate(async options => {
            const view = new PdfViewer.View({ divId: 'viewer', ...options });
            await view.previewFile({ content: { arrayBuffer: window.samplePdf() }, metaData: { fileName: 'a.pdf' } }, { embedMode: 'SIZED_CONTAINER' });
        }, options);
        await open({ renderInWorker: false });
        assert.equal(warnings.length, 0);
        await open({});
        await open({});
        assert.equal(warnings.length, 1);
    } finally {
        await page.close();
    }
});
