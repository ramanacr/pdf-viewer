// The postMessage protocol between the SDK script and the viewer only grows within a version:
// docs/sdk/index.md#versions-and-compatibility. A viewer serves every older SDK of the same
// protocol version, so nothing in protocol-v1.json may disappear from the viewer, and anything new
// must be added to it on purpose (with a changelog entry).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const root = new URL('../../', import.meta.url);
const read = path => readFileSync(new URL(path, root), 'utf8');
const baseline = JSON.parse(read('tests/sdk/protocol-v1.json'));
const cs = read('src/PdfViewer.Web.Engine/Embed/EmbedProtocol.cs');
const js = read('src/PdfViewer.Web/wwwroot/pdfviewer-embed.js');

const all = (re, text) => [...new Set([...text.matchAll(re)].map(m => m[1]))].sort();
const classBody = name => {
    const start = cs.indexOf(`public static class ${name}`);
    assert.ok(start >= 0, `class ${name}`);
    return cs.slice(start, cs.indexOf('\n}', start));
};
const sorted = list => [...list].sort();

function sameSet(actual, expected, what) {
    const missing = expected.filter(x => !actual.includes(x));
    const added = actual.filter(x => !expected.includes(x));
    assert.deepEqual({ missing, added }, { missing: [], added: [] },
        `${what}: an entry of protocol-v1.json is missing (a breaking change: older SDKs use it), or a new one is not recorded there`);
}

test('both sides speak the protocol of the baseline', () => {
    assert.equal(cs.match(/const string Name = "([^"]+)"/)[1], baseline.protocol);
    assert.equal(Number(cs.match(/const int Version = (\d+)/)[1]), baseline.version);
    assert.equal(js.match(/const PROTOCOL = '([^']+)'/)[1], baseline.protocol);
    assert.equal(Number(js.match(/const PROTOCOL_VERSION = (\d+)/)[1]), baseline.version);
});

test('messages to the viewer: the viewer reads every one, the SDK sends no other', () => {
    sameSet(all(/"(\w+)" => Parse\w+\(/g, cs), baseline.toViewer, 'messages the viewer reads');
    const sent = all(/type: '(\w+)'/g, js);
    assert.deepEqual(sent.filter(t => !baseline.toViewer.includes(t)), [], 'the SDK sends a message type the baseline lacks');
});

test('messages to the host page: the viewer sends only these, and the SDK reads them all', () => {
    sameSet(all(/Write\("(\w+)"/g, cs), baseline.toHost, 'messages the viewer sends');
    const at = js.indexOf('_onMessage(e) {');
    assert.ok(at >= 0, '_onMessage');
    const read = all(/case '(\w+)':/g, js.slice(at, js.indexOf('\n        }\n', at)));
    assert.deepEqual(baseline.toHost.filter(t => !read.includes(t)), [], 'the SDK ignores a message the viewer sends');
});

test('API methods: the viewer answers every one, and the SDK calls no other', () => {
    sameSet(all(/\["(\w+)"\] = EmbedMethod\./g, cs), baseline.methods, 'methods the viewer answers');
    const called = all(/call\(\s*'(\w+)'/g, js);
    assert.ok(called.length >= 20, `found ${called.length} calls in the SDK`);
    assert.deepEqual(called.filter(m => !baseline.methods.includes(m)), [], 'the SDK calls a method the baseline lacks');
});

test('events: the viewer keeps firing every one', () => {
    sameSet(all(/const string \w+ = "(\w+)"/g, classBody('EmbedEvents')), baseline.events, 'events');
});

test('error codes: the viewer keeps them, and the SDK knows each one', () => {
    const viewer = all(/const string \w+ = "(\w+)"/g, classBody('EmbedErrors'));
    sameSet(viewer, baseline.errors, 'error codes');
    const enumBody = js.slice(js.indexOf('ErrorCode = Object.freeze'), js.indexOf('});', js.indexOf('ErrorCode = Object.freeze')));
    const sdk = all(/(\w+): '\1'/g, enumBody);
    assert.deepEqual(viewer.filter(c => !sdk.includes(c)), [], 'a viewer error code is missing from View.Enum.ErrorCode');
});

test('features: announced in ready, and listed in the baseline', () => {
    const features = all(/"(\w+)"/g, cs.match(/Features = \[([^\]]*)\]/)[1]);
    sameSet(features, sorted(baseline.features), 'features');
});
