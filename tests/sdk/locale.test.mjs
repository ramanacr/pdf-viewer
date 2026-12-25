// Every text the viewer shows a reader through T(...) (src/PdfViewer.Web/Components/Viewer.Language.cs)
// is in every language of wwwroot/locale, with the same placeholders, and no file has a text nobody uses.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';

const root = new URL('../../src/', import.meta.url);
const read = path => readFileSync(new URL(path, root), 'utf8');
const components = readdirSync(new URL('PdfViewer.Web/Components/', root)).filter(f => /^(Viewer|OutlineTree).*\.(cs|razor)$/.test(f));
const code = components.map(f => read(`PdfViewer.Web/Components/${f}`)).join('\n');
const unescape = s => JSON.parse(`"${s}"`);
const string = '"((?:[^"\\\\]|\\\\.)*)"';
const all = (text, pattern) => [...text.matchAll(new RegExp(pattern, 'g'))].map(m => unescape(m[1]));
const between = (text, start, end) => {
    const from = text.indexOf(start);
    assert.ok(from >= 0, `${start} is in the source`);
    return text.slice(from, text.indexOf(end, from));
};

const editSession = read('PdfViewer.Web.Engine/Annotations/ViewerEditSession.cs');
const document = read('PdfViewer.Web.Engine/ViewerDocument.cs');
const documentText = read('PdfViewer.Web.Engine/ViewerDocument.Text.cs');
const used = new Set([
    ...all(code, `\\bT\\(\\s*${string}`),
    ...all(code, `\\bT\\([^"\\n;]*\\?\\? ${string}`),
    ...[...code.matchAll(/\bCount\([^,]*, "([^"]*)", "([^"]*)"\)/g)].flatMap(m => [m[1], m[2]]),
    // Names looked up from tables: T(label), T(name), T(state), T(item.Label).
    ...all(between(code, 'ToolButtons', '];'), `\\(Tool\\.\\w+, "[^"]*", ${string}\\)`),
    ...all(between(code, 'EndingNames =', '];'), `\\("\\w+", ${string}\\)`),
    ...all(code, `PdfTextAlignment\\.\\w+, "align-\\w+", ${string}\\)`),
    ...all(between(read('PdfViewer.Web.Engine/Annotations/ViewerToolColors.cs'), 'Palette {', '];'), `, ${string}\\)`),
    ...all(between(editSession, 'public static string Label(ViewerAnnotationKind', '};'), `=> ${string}`), 'Callout',
    ...all(between(editSession, 'ReviewStates {', '];'), string),
    // Why a document or a field cannot be changed, and what the first change of a signed one means.
    ...all(between(document, 'public string? EditRestriction', 'null;'), string),
    ...all(between(document, 'public string? EditRestriction', '};'), string),
    ...all(between(document, 'public string? EditNotice', 'null;'), string),
    ...all(between(documentText, 'public string? TextEditRestriction', ';'), string),
    ...all(editSession, `Restriction\\(${string}\\)`), ...all(editSession, `refusal = "(This field[^"]*)"`),
    // Why a document does not open, and where a link goes.
    ...all(document, `ViewerOpenException\\(ViewerOpenFailure\\.\\w+,\\s*${string}`),
    ...all(read('PdfEngine.Vector/Services/PdfLinkTargets.cs'), `new PdfLinkTarget\\(PdfLinkTargetKind\\.\\w+, ${string}\\)`),
    ...all(read('PdfEngine.Vector/Services/PdfLinkTargets.cs'), `OutsideMessage = ${string}`),
    ...all(between(code, 'Task<string?> PrintCoreAsync', 'return DocumentClosed'), `(?:return|\\?\\?) ${string}`),
    // Failures of a custom stamp and of an edit that a reader can cause.
    ...all(read('PdfViewer.Web/Components/Viewer.CustomStamps.cs'), `ViewerAnnotationException\\("(?!addCustomStamp)([^"]*)"\\)`),
    'That annotation is no longer there.', 'The PDF is encrypted. Use an unencrypted copy.',
    'The picture cannot be read: it is damaged or incomplete.', 'The picture cannot be read: it is not a PNG or JPEG that can be decoded.',
    'This picture is too large to make a stamp on this device. Choose a smaller one.',
]);

const folder = new URL('PdfViewer.Web/wwwroot/locale/', root);
const languages = readdirSync(folder).map(f => f.replace('.json', ''));
const placeholders = text => [...new Set(text.match(/\{\d+\}/g) ?? [])].sort().join();

test('the languages of the viewer are the files of wwwroot/locale', () => {
    const listed = between(code, 'string[] Languages', '];').match(/"[a-z]+"/g).map(s => s.slice(1, -1));
    assert.deepEqual(listed.sort(), languages.sort());
});

for (const language of languages) {
    test(`locale ${language}: every text, its placeholders, and nothing unused`, () => {
        const texts = JSON.parse(readFileSync(new URL(`${language}.json`, folder), 'utf8'));
        assert.deepEqual([...used].filter(k => !(k in texts)), [], 'missing');
        assert.deepEqual(Object.keys(texts).filter(k => !used.has(k)), [], 'unused');
        for (const [english, text] of Object.entries(texts)) {
            assert.ok(text.trim(), english);
            assert.equal(placeholders(text), placeholders(english), english);
        }
    });
}
