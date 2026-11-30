// Tests of the npm package (packages/pdfviewer-embed): its entry exports the SDK, its version
// matches the script's, and the viewer's default place is the project's site. The package's copy
// of pdfviewer-embed.js is made by the npm workflow; run with `node --test tests/sdk` after
// copying it there.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const dir = new URL('../../packages/pdfviewer-embed/', import.meta.url);
const copied = existsSync(fileURLToPath(new URL('pdfviewer-embed.js', dir)));
const pkg = JSON.parse(readFileSync(new URL('package.json', dir), 'utf8'));

test('the package entry exports the SDK', { skip: !copied && 'pdfviewer-embed.js is not copied into the package' }, async () => {
    const sdk = await import(new URL(pkg.exports['.'], dir).href);
    assert.equal(typeof sdk.View, 'function');
    assert.equal(typeof sdk.PdfViewerError, 'function');
    assert.equal(sdk.default, globalThis.PdfViewer);
    assert.equal(sdk.version, pkg.version);
});

const engineCopied = existsSync(fileURLToPath(new URL('pdfviewer-engine.mjs', dir)));

test("the engine entry exports the headless engine, with the project's site as its default", { skip: !engineCopied && 'pdfviewer-engine.mjs is not copied into the package' }, async () => {
    const engine = await import(new URL(pkg.exports['./engine'].default, dir).href);
    assert.equal(typeof engine.createEngine, 'function');
    assert.equal(typeof engine.PdfEngineError, 'function');
    assert.equal(engine.version, pkg.version);
    // Creating an engine starts nothing: the worker starts at the first open.
    const created = engine.createEngine();
    assert.equal(created._url.href, 'https://ramanacr.github.io/pdf-viewer/demo/js/render-worker.js?v=' + pkg.version);
    created.dispose();
});

test('the package lists only its own files', () => {
    assert.deepEqual([...pkg.files].sort(), ['LICENSE', 'README.md', 'engine.d.ts', 'engine.mjs', 'index.mjs', 'pdfviewer-embed.js', 'pdfviewer-engine.mjs']);
    assert.equal(pkg.license, 'MIT');
    assert.equal(pkg.repository.directory, 'packages/pdfviewer-embed');
});
