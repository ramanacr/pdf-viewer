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
    const sdk = await import(new URL(pkg.exports['.'].default, dir).href);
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
    assert.deepEqual([...pkg.files].sort(), ['CHANGELOG.md', 'LICENSE', 'README.md', 'engine.d.ts', 'engine.mjs', 'index.d.ts', 'index.mjs', 'pdfviewer-embed.js', 'pdfviewer-engine.mjs', 'script.d.ts']);
    assert.equal(pkg.license, 'MIT');
    assert.equal(pkg.repository.directory, 'packages/pdfviewer-embed');
});

test('every entry has its types, and the types file of each is in the package', () => {
    for (const [entry, target] of Object.entries(pkg.exports)) {
        if (entry === './package.json') continue;
        assert.equal(typeof target.types, 'string', `${entry} has no types`);
        assert.ok(pkg.files.includes(target.types.replace(/^\.\//, '')), `${target.types} is not in files`);
        assert.ok(existsSync(fileURLToPath(new URL(target.types, dir))), `${target.types} does not exist`);
    }
    assert.equal(pkg.types, pkg.exports['.'].types);
});

/** The string literals of a union type in index.d.ts: `export type Name = 'A' | 'B' …;`. */
function unionOf(source, name) {
    const match = new RegExp(`export type ${name} =([^;]*);`).exec(source);
    assert.ok(match, `index.d.ts has no type ${name}`);
    return [...match[1].matchAll(/'([A-Z_]+)'/g)].map(m => m[1]).sort();
}

test("the types name the same enum values as the script", { skip: !copied && 'pdfviewer-embed.js is not copied into the package' }, async () => {
    const sdk = await import(new URL(pkg.exports['.'].default, dir).href);
    const types = readFileSync(new URL('index.d.ts', dir), 'utf8');
    const Enum = sdk.View.Enum;
    const pairs = { EmbedMode: 'EmbedMode', ViewMode: 'ViewMode', CallbackType: 'CallbackType', ApiResponseCode: 'ApiResponseCode', ErrorCode: 'ErrorCode', Events: 'EventType', AnnotationEvents: 'AnnotationEventType' };
    assert.deepEqual(Object.keys(Enum).sort(), Object.keys(pairs).sort());
    for (const [runtime, type] of Object.entries(pairs)) {
        assert.deepEqual(unionOf(types, type), Object.keys(Enum[runtime]).sort(), `${type} in index.d.ts differs from View.Enum.${runtime}`);
    }
});

test('the changelog has a dated entry for this version, under any Unreleased section', () => {
    const changelog = readFileSync(new URL('CHANGELOG.md', dir), 'utf8');
    const headings = [...changelog.matchAll(/^## (.+)$/gm)].map(m => m[1]);
    const prefix = `${pkg.version} (`;
    const isEntry = h => h.startsWith(prefix) && /^\d{4}-\d{2}-\d{2}\)$/.test(h.slice(prefix.length));
    assert.ok(headings.some(isEntry), `CHANGELOG.md has no "## ${pkg.version} (YYYY-MM-DD)" entry`);
    const unreleased = headings.findIndex(h => /^Unreleased\b/i.test(h));
    assert.ok(unreleased <= 0, 'an Unreleased section must be the first entry');
});
