---
title: Web embed SDK
permalink: /sdk/
---

# Web embed SDK

Show PDF files in your web page with PDF Viewer Native's own engine. The engine runs in the
reader's browser as WebAssembly. There is no client ID, no account, no server and no telemetry:
the file goes from your page to the viewer in the same browser tab, and nowhere else.

The JavaScript API follows the
[Adobe PDF Embed API](https://developer.adobe.com/document-services/docs/overview/pdf-embed-api/howtos/),
so code written for it needs few changes. Status: **version 0.8, preview** (viewing, annotations,
forms, saving, and large files by range requests). The API can change before version 1.0; see the
[roadmap to 1.0](#roadmap-to-10).

**[Examples](examples/)**: full window, sized container, in line, light box, events and APIs,
file picker, annotations and saving, forms, large files, React and Angular, and an Angular
renderer for the [headless engine](#headless-engine).

## Compared with the Adobe PDF Embed API

{% include adobe-compare.md %}

## Quick start

```html
<div id="viewer" style="height: 600px"></div>
<script src="https://ramanacr.github.io/pdf-viewer/demo/pdfviewer-embed.js"
        integrity="sha384-REPLACE_ME" crossorigin="anonymous"></script>
<script>
  const view = new PdfViewer.View({ divId: 'viewer' });
  view.previewFile(
    { content: { location: { url: '/files/report.pdf' } }, metaData: { fileName: 'report.pdf' } },
    { embedMode: 'SIZED_CONTAINER' });
</script>
```

As an ES module:

```js
import { View } from 'https://ramanacr.github.io/pdf-viewer/demo/pdfviewer-embed.mjs';
const view = new View({ divId: 'viewer' });
```

Your page must be served over `http` or `https` (not opened as a `file:`).

From npm, for a bundler:

```bash
npm install pdfviewer-embed
```

```js
import { View } from 'pdfviewer-embed';
const view = new View({ divId: 'viewer' });
```

The package holds the SDK script only. The viewer comes from this site by default; pass `baseUrl`
to use your own copy (see [Production](#production)).

Replace `sha384-REPLACE_ME` with the current value: copy it from
<https://ramanacr.github.io/pdf-viewer/demo/pdfviewer-embed.integrity.json> (each deploy writes it).
With `integrity`, the browser runs the script only when its bytes match the hash. The value changes
when the script changes, and then the old value stops the script from loading: for a page that must
keep working, see [Production](#production). For the ES module, `import` takes no `integrity`
attribute; an [import map](https://developer.mozilla.org/en-US/docs/Web/HTML/Reference/Elements/script/type/importmap)
with an `integrity` entry does, in the browsers that support it.

### Host the viewer yourself

The SDK script lives next to the viewer: `pdfviewer-embed.js` is in the viewer's folder (`/demo/`
on this site). To host everything yourself, publish `src/PdfViewer.Web`
(see its [README](https://github.com/ramanacr/pdf-viewer/tree/main/src/PdfViewer.Web#run-locally)),
serve the `wwwroot` folder as static files, set its `<base href>` to the folder's path, and load
`pdfviewer-embed.js` from there. `baseUrl` is only needed when the script is not in the viewer's
folder:

```js
new PdfViewer.View({ divId: 'viewer', baseUrl: 'https://cdn.example.com/pdf-viewer/' });
```

### Self-hosted fonts

A PDF often uses fonts that it does not embed. The viewer then draws the text with its own
fonts: Liberation (Latin, Greek, Cyrillic, Hebrew) and Noto (Arabic, Hebrew, Indic scripts,
Sinhala, Thai, math, symbols, and Chinese, Japanese and Korean in slices), all under the SIL
Open Font License 1.1. They are files in the viewer's `fonts/` folder, next to `index.html`.

1. The viewer fetches a font file only when a page needs a character from it. A document that
   embeds its fonts fetches none.
2. Every request goes to the viewer's own origin, so no font request goes to Google Fonts or to
   another third party. The path check in the viewer and in its render worker enforces this
   (`EmbedFrame.ParseFontBase` and `js/font-base.js`: only a plain absolute path is used). The
   viewer page's Content-Security-Policy (`connect-src 'self'`) is extra defence on the main
   page; a meta Content-Security-Policy does not apply inside the dedicated render worker.
3. The viewer checks each Noto file against the size and SHA-256 in `fonts/noto/index.json`,
   which must give both for every file. This catches corrupted, partial or mismatched (for
   example stale cached) copies; it is not protection against tampering, because the index comes
   from the same origin as the files. A copy that does not match is fetched once more past the
   browser's HTTP cache. If that copy does not match either, it is not used, and its text is
   reported as missing.

When you host the viewer, host it with the Noto fonts. App releases after 4.4.0 have them ready
as [release downloads](https://github.com/ramanacr/pdf-viewer/releases/latest):

- `pdfviewer-web-<version>.zip`: the whole viewer, ready to host, with all the fonts and their
  licences. Unpack it to a folder of your site. For a folder that is not the site's root, set the
  `<base href>` in `index.html` to that folder, such as `/pdf-viewer/`.
- `pdfviewer-fonts-<version>.zip`: only the font folder (the Liberation files and `noto/`), for a
  viewer you publish yourself. Unpack it over the viewer's `fonts/`, or to the folder that `fontBaseUrl` names.

To build the fonts yourself, run `eng/webdemo/noto_fonts.py` as in the viewer's
[README](https://github.com/ramanacr/pdf-viewer/tree/main/src/PdfViewer.Web#run-locally).
Without them, the viewer still works; only text that needs them is not drawn.

To keep the fonts in another folder of the viewer's origin (for example one folder shared by
several viewer versions), set `fontBaseUrl`. The folder must have the same layout as `fonts/`
(the Liberation files, and `noto/` with its `index.json`):

```js
new PdfViewer.View({
    divId: 'viewer',
    baseUrl: 'https://pdf.example.com/viewer/2.1/',
    fontBaseUrl: 'https://pdf.example.com/shared/pdf-fonts/',   // or '/shared/pdf-fonts/'
});
```

A relative `fontBaseUrl` is taken from the viewer's folder. A URL on another origin throws
`INVALID_ARGUMENT`: the viewer takes only a path on its own origin, and fonts never come from a
third party.

### Production

The files on this site change on each deploy, without notice. `integrity` on the script tag pins
only the SDK script: the viewer that it loads in the frame (`index.html`, the app and the engine)
is not pinned by it. For production:

1. Host a copy of the viewer and the SDK yourself, from a release or a commit that you chose
   (see [Host the viewer yourself](#host-the-viewer-yourself)). Update it when you decide to.
2. Serve the viewer from another origin than your pages, for example `https://pdf.example.com`
   for pages on `https://www.example.com` (see [Same-origin viewer](#same-origin-viewer)), and
   set `isolation: 'require'`.
3. Send a `frame-ancestors` header for the viewer (see [Who can frame the viewer](#who-can-frame-the-viewer)).
4. Load the SDK script with `integrity`, the hash of your copy.

## TypeScript

The npm package has types for the whole API (`pdfviewer-embed`), the headless engine
(`pdfviewer-embed/engine`) and the classic script's global `PdfViewer`
(`pdfviewer-embed/script`). An event is narrowed by its `type`:

```ts
import { View, type ViewerEvent } from 'pdfviewer-embed';

view.registerCallback('EVENT_LISTENER', (event: ViewerEvent) => {
  if (event.type === 'PAGE_VIEW') console.log(event.data.pageNumber);   // a number
});
```

## `new PdfViewer.View(options)`

| Option | Meaning |
| --- | --- |
| `divId` | The id of the element that holds the viewer. Required. |
| `baseUrl` | Where the viewer files are. Default: the folder of `pdfviewer-embed.js`. |
| `fontBaseUrl` | Where the viewer's bundled fonts are: a folder on the viewer's own origin. Default: `fonts/` next to the viewer. See [Self-hosted fonts](#self-hosted-fonts). |
| `locale` | The language of the viewer's text, as a tag such as `'de'` or `'pt-BR'`. English (the default), German (`de`), Spanish (`es`), French (`fr`), Japanese (`ja`) and Portuguese (`pt`, as in Brazil). Only the language counts, not the region; the viewer is in English for any other. Error messages of the API stay in English. |
| `isolation` | `'warn'` (default) or `'require'`: what to do when the viewer has the same origin as your page. `'warn'` writes one console warning; `'require'` throws `INVALID_ARGUMENT`. See [Same-origin viewer](#same-origin-viewer). |
| `renderInWorker` | `true` to draw pages in a Web Worker, so the reader's main thread stays free; `false` (default) draws them on the main thread, which a same-origin viewer shares with your page. Preview: see [Rendering in a worker](#rendering-in-a-worker). |

`view.destroy()` removes the viewer from the page (not in the Adobe API).

## `view.previewFile(file, config)`

Returns a Promise. It resolves with a viewer object when the document is open, and rejects with
a `PdfViewer.PdfViewerError` when it cannot be shown. Call it again to show another file in the
same View.

### File

```js
{
  content: { location: { url, headers: [{ key, value }], credentials, rangeRequests } }   // or
           { promise, linearizationInfo }                    // promise resolves to an ArrayBuffer, typed array or Blob
           { arrayBuffer },                                  // an ArrayBuffer, typed array or Blob
  metaData: { fileName, id, hasReadOnlyAccess, password },
}
```

- **`location`.** Your page fetches the URL, with `fetch`, so your page's own rules apply: the
  headers you give, cookies for your own site, and the server's CORS rules for another site.
  Add `credentials: 'include'` to `location` to send cookies to another site. The viewer itself
  never fetches the file: its Content-Security-Policy allows only its own files. When the server
  answers range requests, the file is read by ranges (see [large files](#large-files));
  `rangeRequests: false` reads it whole.
- **`linearizationInfo`** (with `promise`): read the file by ranges through your own functions,
  as in Adobe's API. See [large files](#large-files).
- **`promise` and `arrayBuffer`.** The SDK copies the bytes and transfers the copy to the
  viewer, so your buffer stays usable.
- **`metaData.fileName`** is shown in the viewer and used for Download and Save. **`id`** comes
  back in `getPDFMetadata()` and as `target.source` of annotations. **`hasReadOnlyAccess: true`**
  removes the annotation tools and form filling; the annotation manager can read, but its
  changes reject with `NOT_ALLOWED`.
- **`metaData.password`** opens an encrypted file without asking the reader (at most 1024
  characters). When it does not open the file, `previewFile` rejects with `WRONG_PASSWORD` and the
  reader is not asked. Without it, the viewer asks the reader. See
  [password-protected files](#password-protected-files).
- Largest file: 512 MB. For `location`, the SDK counts the bytes as they arrive and stops the
  download (`TOO_LARGE`) as soon as there are more; a `Content-Length` that is already too large
  fails at once. A Blob is checked by its size before it is read.

### Config

| Key | Values | Default | Notes |
| --- | --- | --- | --- |
| `embedMode` | `FULL_WINDOW`, `SIZED_CONTAINER`, `IN_LINE`, `LIGHT_BOX` | `FULL_WINDOW` | See [embed modes](#embed-modes). |
| `defaultViewMode` | `FIT_WIDTH`, `FIT_PAGE`, `TWO_COLUMN`, `TWO_COLUMN_FIT_PAGE`, `CONTINUOUS`, `SINGLE_PAGE` | `FIT_WIDTH` | In line, fit page is fit width. `CONTINUOUS` is `FIT_WIDTH` and `SINGLE_PAGE` is `FIT_PAGE` (pages still scroll). |
| `showDownloadPDF` | `true`, `false` | `true` | Download saves the bytes you gave, or the annotated document with `downloadWithAnnotations`. |
| `showPrintPDF` | `true`, `false` | `true` | See [printing](#printing). Disabled when the document forbids printing. |
| `showZoomControl` | `true`, `false` | `true` | |
| `showBookmarks` | `true`, `false` | `true` | The outline tab of the side panel (full window, light box). |
| `showThumbnails` | `true`, `false` | `true` | The pages tab of the side panel (full window, light box). |
| `showFullScreen` | `true`, `false` | `true` | Sized container only. |
| `showAnnotationTools` | `true`, `false` | `true` | The annotation toolbar, in full window and light box. See [annotations](#annotations). |
| `annotationTools` | An array of `highlight`, `underline`, `strikeout`, `note`, `freetext`, `callout`, `ink`, `square` (or `shape`), `circle`, `line`, `arrow`, `polygon`, `polyline`, `stamp` | every tool | The tools the annotation toolbar shows; the select button always shows. `stamp` also covers custom stamps. `startAnnotationMode` can still start any tool. |
| `enableTextEditing` | `true`, `false` | `false` | The toolbar's Edit text button, in full window and light box: the reader edits the page text in place. See [editing text](#editing-text). |
| `enableAnnotationAPIs` | `true`, `false` | `false` | Needed for `getAnnotationManager()` and its events. |
| `includePDFAnnotations` | `true`, `false` | `false` | The file's own annotations of the [supported types](#annotation-json) are listed and can be changed. With `false` they are drawn but not managed. |
| `enableFormFilling` | `true`, `false` | `true` in full window and light box, else `false` | See [forms](#forms). |
| `downloadWithAnnotations` | `true`, `false` | `false` | Download saves the document with the reader's annotations and form data. |
| `printWithAnnotations` | `true`, `false` | `false` | Print prints the annotations and form data. With `false`, the file as you gave it. |
| `focusOnRendering` | `true`, `false` | `true` for full window and light box | Moves the keyboard focus to the viewer when the file opens. |
| `exitPDFViewerType` | `CLOSE`, `RETURN` | `CLOSE` | The light box's button says "Close" or "Return". |
| `enableSearchAPIs` | `true`, `false` | `false` | Needed for `search()`. |
| `theme` | `system`, `light`, `dark` | `system` | The viewer's colours; pages keep theirs. |
| `showDisabledSaveButton` | `true`, `false` | `false` | With a [`SAVE_API`](#saving-save_api) callback: show the Save button, disabled, before there are changes. |

An unknown key is ignored. A known key with a wrong value rejects the Promise with
`INVALID_ARGUMENT` and a message that names the key.

### Embed modes

| Mode | The viewer |
| --- | --- |
| `FULL_WINDOW` | Fills the element (give it the size of the page). Full toolbar with the file name, side panel with outline, page thumbnails and search results. |
| `SIZED_CONTAINER` | Fills an element that you size. Compact toolbar, no side panel, a full-screen button. |
| `IN_LINE` | Shows every page in the flow of your page. The frame grows to the document's height and your page scrolls; pages are drawn as they come into view. |
| `LIGHT_BOX` | Covers your page, with the file name and a Close (or Return) button above it. Escape closes it and gives the focus back. |

## Large files

A large file does not have to arrive whole before its first page shows. The viewer asks your
page for the byte ranges it needs, as Adobe's and pdf.js's viewers do: the end of the file (the
cross-reference table), the catalog and the root of the page tree, the tree nodes on the path to
page 1, then the objects of each page when it is drawn. The rest
of the file follows in the background, one request at a time, after the first page is on screen.

### With a URL

```js
view.previewFile({ content: { location: { url: 'https://files.example.com/big.pdf' } }, metaData: { fileName: 'big.pdf' } });
```

1. The SDK asks for one byte (`Range: bytes=0-0`). An answer `206 Partial Content` with
   `Content-Range: bytes 0-0/<length>` turns range loading on; any other answer is read as the
   whole file, as before.
2. It reads the last 1 MB and sends it to the viewer with the open message.
3. The viewer asks for ranges with `fetchRange` messages (at most 4 MB each, at most 6 waiting);
   the SDK fetches them from **the URL you gave and no other**, with your headers and
   `credentials`, and checks that each answer is `206` with exactly the bytes asked for.

Files of 1 MB or less are read whole. `rangeRequests: false` turns range loading off.

**Server requirements.** One-range requests (`Range: bytes=a-b`) answered with `206` and
`Content-Range`, as GitHub Pages, S3, Azure Blob Storage, nginx and Apache do for static files.
The file must not change while it is read (the SDK compares the length in every `Content-Range`).
For a file on another origin, CORS must allow your page and **expose `Content-Range`**:

```
Access-Control-Allow-Origin: https://www.example.com
Access-Control-Expose-Headers: Content-Range, Accept-Ranges, Content-Length
```

`Range: bytes=a-b` is a CORS-safelisted header, so no preflight request is needed. Without the
exposed `Content-Range` header the SDK cannot read the length and reads the file whole.
Serve PDFs without `Content-Encoding`: the SDK checks that each answer has exactly the bytes asked for.

### With `linearizationInfo`

As in Adobe's PDF Embed API, give functions that read the file, for example from your own
storage or a service that needs signed requests:

```js
view.previewFile({
  content: {
    promise: fetchWholeFile(),          // used only when the viewer needs the whole file at once
    linearizationInfo: {
      getInfo: () => Promise.resolve({ fileSize }),
      getInitialBuffer: () => readBytes(0, 65535),          // optional: the start of the file
      getFileBufferRanges: ranges =>                         // [{ start, end }], end inclusive
        Promise.all(ranges.map(r => readBytes(r.start, r.end))).then(bufferList => ({ bufferList })),
    },
  },
  metaData: { fileName: 'big.pdf' },
});
```

- `getInfo()` resolves with `{ fileSize }` (a whole number of bytes, at most 512 MB).
- `getInitialBuffer()`, optional, resolves with the first bytes of the file (an `ArrayBuffer` or
  typed array), or `{ buffer, start }` for bytes from another offset.
- `getFileBufferRanges(ranges)` gets `[{ start, end }]` (`end` inclusive, as in an HTTP `Range`
  header) and resolves with `{ bufferList: [ArrayBuffer, …] }` or an array of buffers, one per
  range, each exactly `end - start + 1` bytes long.
- `content.promise` is read only when `linearizationInfo` fails (then the file is read whole from
  it, as without `linearizationInfo`). To avoid reading the file twice, give a promise that starts
  its download only when it is awaited (a `then`-able object), as the large-file example does.

Only the shape of these functions follows Adobe's documentation; the details above (end
inclusive, `bufferList`) are this SDK's and were not tested against Adobe's viewer.

### While the rest of the file loads

- Pages draw and their text can be selected; scrolling to a page fetches its ranges first.
- Calls that need the whole file wait for it: `getPDFMetadata()`, `search()`, the annotation
  manager, Download, Save. The annotation tools, form fields and the outline appear when the
  file is complete. A password-protected file asks for its password as usual.
- `APP_RENDERING_DONE` (see [events](#events)) tells when the first page is on screen and how
  many bytes the viewer had read by then.

### Fallbacks

- A server without range support, an unreadable `Content-Range`, or a file of 1 MB or less: the
  file is read whole, as before.
- A damaged file whose cross-reference table must be rebuilt by scanning the whole file: the
  viewer reads it whole at once, then opens it as usual.
- A page that still needs bytes after its objects were fetched (for example an object the
  cross-reference table places wrongly): the viewer fetches them and draws the page again; after
  12 rounds it reads the whole file.
- A range request that fails (network, HTTP error, timeout after 60 s): at open, `previewFile`
  rejects with `NETWORK_ERROR`; later, the page is left undrawn (the viewer's status names the
  error) and a zoom change draws it again. If the background read of the rest fails, it tries
  again after 2, 4, 8 and 16 s (when a page is drawn), from where it stopped; after five failures
  the viewer shows a **Try again** button. The host page aborts its own fetches after 60 s without
  an answer, and when the viewer is closed or another file is opened.
- An object whose bytes, by the cross-reference table, would pass a cap (one page needs more than
  256 MB, the document's structure or one round of missing bytes more than 32 MB): the cap is
  checked before the bytes are asked for, and the viewer reads the whole file instead.
- A page tree whose `/Count` values do not match their kids, that has a loop, or that is too deep
  to walk lazily (a page not found after 12 rounds): the viewer reads the whole page tree, as
  before this change, and stays on range requests. If the real page count differs from the
  root's `/Count`, the page list is corrected.
- Two files opened one after the other: only the second shows, even when the first finishes last;
  the first `previewFile` rejects with `CLOSED`.

### How it works

The engine (`PdfEngine.Vector`, shared with the Windows viewer) reads PDFs through a synchronous
byte source. `PdfRangedDocument` puts a 4 KB block cache under it (`PdfChunkCache`, least
recently used first, 64 MB by default, the current page's blocks always kept; while a document
opens, the cache passes its cap by at most the 32 MB a round may fetch). Before a page is
parsed, `PdfRangePlanner` walks its objects level by level from the page dictionary (resources,
fonts, images, annotations; not `/Parent` or links to other pages) and fetches each level's byte
ranges (an object runs from its cross-reference offset to the next object's). Then the page is
parsed and drawn synchronously from the cache. A read of a block that is not there records the
miss; the operation is repeated on a fresh parse after the missing bytes arrive. Documents
opened from memory or from a file do not use any of this.

The page tree is lazy (`PdfPageTree.IsLazy`, `PdfRangedOptions.LazyPageTree`). The page count is
the root's `/Count`, checked against the number of objects in the file before anything is sized
by it. A page is found when it is first needed: from the root, the engine goes down to the kid
whose `/Count` holds the page, one level per round of requests. A node with one kid per page
goes straight to the kid; in other nodes every kid is read (at most 64 more per round), and the
kids' pages must add up to the node's `/Count`. A loop, a kid listed twice, a tree deeper than
`PdfSecurityLimits.MaxPageTreeDepth` or a count that does not add up turns the lazy tree off (see
fallbacks). Pages not read yet are laid out at the first page's size. When a page of another
size is read (before it is drawn) or when the whole file is in, the layout is corrected
(`ViewerDocument.PagesChanged`). Below a node, the engine checks only the counts on the path to
a page. A wrong `/Count` in a node beside that path can put pages in the wrong order until the
whole file is read; the viewer then draws again the pages it drew.

### Measured

A generated file of 320 pages, each with a 224 × 224 image stored uncompressed (46.2 MB, not
linearized, objects written page by page), served by `eng/webdemo/serve.mjs` on the same machine,
headless Chrome 155, time from the host page's start to the first page on screen (it includes the
viewer's own start, about 1 s), three runs:

| File | Network | Whole file | By ranges | Read before the first page |
| --- | --- | --- | --- | --- |
| Page objects spread through the file | loopback | 2.4 to 3.1 s | 1.6 to 1.7 s | 1.2 MB (2.5 %), 6 requests |
| The same | 50 Mbit/s, 40 ms (`serve.mjs`) | 10.7 to 10.9 s | 2.4 to 2.7 s | 1.2 MB (2.5 %), 6 requests |
| The same | 50 Mbit/s, 40 ms (in the page) | | 1.5 to 1.6 s | 1.2 MB (2.5 %), 4 requests |
| The same, with object streams (`PdfOptimizer`) | loopback | 1.5 to 2.3 s | 1.5 to 2.3 s | 1.2 MB (2.5 %), 5 requests |
| The same, with object streams | 50 Mbit/s, 40 ms | 9.3 to 10.4 s | 2.9 to 3.1 s | 1.2 MB (2.5 %), 5 requests |

Before the lazy page tree, the file with spread-out page objects needed one request per page to
open (2.4 MB in 318 requests): 2.5 to 2.9 s on loopback, 21.4 to 21.6 s at 50 Mbit/s and 40 ms
through `serve.mjs` (Chrome sent the requests for the same URL almost one at a time), and 5.1
to 5.4 s with the network simulated in the page. Now the first page needs the end of the file,
page 1's dictionary and page 1's objects, whatever the number of pages. The object-stream rows
were measured before the change; such files open in a few requests either way. The spread-out
rows were measured on 2026-10-27 with warm browser caches (the viewer itself was not
downloaded again). The [large-file example](examples/large-file.html) repeats the measurement
in your browser.

## Events

The annotation manager has its own events: see [annotation events](#annotation-events).

```js
view.registerCallback(PdfViewer.View.Enum.CallbackType.EVENT_LISTENER,
  event => console.log(event.type, event.data),
  { listenOn: ['PAGE_VIEW', 'TEXT_COPY'] });   // leave listenOn out to hear every event
```

| Event | `data` | When |
| --- | --- | --- |
| `DOCUMENT_OPEN` | `fileName`, `numPages` | The document is open. |
| `PAGE_VIEW` | `pageNumber` | The current page changes (also once when the document opens). |
| `ZOOM_CHANGE` | `zoom` (1 is 100 %) | The zoom changes, by the reader, an API or a fit. |
| `TEXT_SEARCH` | `searchedText` | A search starts, from the search box or `search()`. |
| `TEXT_COPY` | `copiedText` | The reader copies selected text (`Ctrl`+`C`). |
| `DOCUMENT_DOWNLOAD` | `fileName` | The reader downloads the file. |
| `DOCUMENT_PRINT` | `fileName` | The pages are ready and the print dialog opens. |
| `PREVIEW_ERROR` | `code`, `message`, `trace` | `previewFile` failed (the Promise rejects too). `trace` tells how far it came: see [When a file does not open](#when-a-file-does-not-open). |
| `PAGE_CONTENT_MISSING` | `pageNumber`, `imagesNotDrawn`, `textNotDrawn` | A page was drawn without some of its content: images that are damaged, over a size limit or in an unknown format (those over a pixel limit count as one), or text no font could be loaded for. Once per page of a document. The reader sees a notice too. |
| `APP_RENDERING_DONE` | `pageNumber`, `ms`, `bytesRead`, `fileSize`, `ranged` | The first page of a file is on screen. `ms` counts from the viewer's open; `bytesRead` is what it had read of the file by then. |
| `PDF_VIEWER_OPEN` | `fileName` | `previewFile` starts. |
| `PDF_VIEWER_READY` | `{}` | The viewer has started in its frame (once per frame). |
| `APP_RENDERING_START` | `fileName` | The file goes to the viewer to be opened. |
| `PDF_VIEWER_CLOSE` | `{}` | The viewer is removed: `destroy()`, the light box closed, or another embed mode replacing it. |
| `HYPERLINK_OPEN` | `type: 'external'`, `pageNumber`, `x`, `y`, `url` | The reader clicks a web or email link; the viewer then asks before it opens it. `x` and `y` are the link's top-left corner in points from the top-left of the page, as `gotoLocation` takes them. |
| `BOOKMARK_ITEM_CLICK` | `title`, `fileName` | The reader chooses an entry in the outline panel (not `openBookmark`). |
| `TEXT_EDITED` | `action` (`edit`, `undo` or `redo`), `pageNumber` (the edited page; `null` for an undo or redo) | The reader edited the page text (`enableTextEditing`), or took an edit back or made it again. The text is not sent: read the document from [`SAVE_API`](#saving-save_api). |
| `FORM_FIELD_VALUE_CHANGED` | `name`, `value` (an array for a list box) | The reader changed a form field, once the value is written (a value the field's validation refuses fires nothing). Not for the [form APIs](#form-apis)' own changes, nor for calculated fields. |

In a normal open the order is `PDF_VIEWER_OPEN`, `PDF_VIEWER_READY` (for a new frame),
`APP_RENDERING_START`, `DOCUMENT_OPEN`, `APP_RENDERING_DONE`.

### When a file does not open

The error of `previewFile` and the `PREVIEW_ERROR` event have a `trace`:

```js
{ steps: [{ step: 'viewer-ready', ms: 2140 }, { step: 'file-ready', ms: 2615 }],
  totalMs: 62630, longestStallMs: 38, pageHidden: false }
```

| Step | Done when |
| --- | --- |
| `file-ready` | Your page has the file, or for a file read by ranges, its length and its end. |
| `viewer-ready` | The viewer has started in its frame. |
| `sent-to-viewer` | The file went to the viewer. |
| `opened` | The viewer opened it. |

The first step that is missing is the one that failed. `longestStallMs` is the longest time that your
page's thread could not run: a high value means that something on the page (or a same-origin viewer
that draws on it) blocked it, not the server. For network, HTTP and viewer failures the same facts go to the
console, and also when a file opens after a stall of 5 s or more. The trace has no file name,
URL or content, and the SDK sends it nowhere.

**File preview events** come only to a callback registered with `enableFilePreviewEvents: true`,
as in Adobe's API:

```js
view.registerCallback(PdfViewer.View.Enum.CallbackType.EVENT_LISTENER, onEvent,
  { enableFilePreviewEvents: true, listenOn: ['PAGES_IN_VIEW_CHANGE', 'PREVIEW_PAGE_CLICK'] });
```

| Event | `data` | When |
| --- | --- | --- |
| `PREVIEW_PAGE_CLICK` | `pageNumber` | The reader clicks a page (a drag that selects or draws is not a click). |
| `PAGES_IN_VIEW_CHANGE` | `startPage`, `endPage`: each `{ pageNumber, fractionVisible }` | The first or last page in view changes. `fractionVisible` is the part of the page's height in view, 0 to 1. |
| `CURRENT_ACTIVE_PAGE` | `pageNumber` | The current page changes, with `PAGE_VIEW`. |

Events go only to your callbacks, in your page. `enablePDFAnalytics` and similar options do not
exist: there is nothing to send events to.

## APIs

```js
const viewer = await view.previewFile(file, config);
const apis = await viewer.getAPIs();
```

Every method returns a Promise.

| Method | Result |
| --- | --- |
| `getPDFMetadata()` | `{ numPages, pdfTitle, author, subject, keywords, creator, producer, creationDate, modDate, pdfVersion, isEncrypted, isTagged, canCopy, canPrint, wasRepaired, isSigned, certificationLevel, fileSize, fileName, id }`. Dates are `"YYYY-MM-DDTHH:mm:ss"` as written in the file, or `null`. `isSigned` is `true` when the file has a signed signature field or a certification signature; `certificationLevel` is the certification signature's DocMDP level (1, 2 or 3), or `null`. See [signed and certified files](#signed-and-certified-files). |
| `getCurrentPage()` | The page number. |
| `gotoLocation(pageNumber, x, y)` | Scrolls the point (x, y) of the page to the top-left of the view. **x and y are PDF points from the top-left corner of the page as shown.** Adobe does not document its origin; if you port code that assumed the bottom-left, use `pageHeight - y`. Both default to 0. |
| `getPageZoom(pageNumber)` | The zoom of that page (all pages share one zoom, so this is the view's zoom). Rejects with `INVALID_ARGUMENT` for a page the document does not have. |
| `getSelectedContent()` | `{ type: 'text', data }`: the selected text, `''` when none. Rejects with `NOT_ALLOWED` when the document forbids copying (see [Copy protection](#copy-protection)). |
| `enableTextSelection(enabled)` | `false` clears the selection and stops the reader selecting text (dragging, Ctrl+A); like Adobe, it also hides the highlight, underline and strikeout tools. `true` turns it back on. On by default. |
| `clearPageSelection(pageNumber)` | Clears the selection when it is on that page. |
| `getBookmarkAPIs()` | `{ getBookmarks(), openBookmark(id) }`; see [Bookmarks and attachments](#bookmarks-and-attachments). |
| `getAttachmentAPIs()` | `{ getAttachments(), getAttachmentBuffer(name) }`; see [Bookmarks and attachments](#bookmarks-and-attachments). |
| `getFormAPIs()` | `{ getFields(), setFieldValues(values), resetForm(names), exportFormData(format), importFormData(data) }`; see [form APIs](#form-apis). |
| `getZoomAPIs()` | `{ zoomIn(), zoomOut(), setZoomLevel(level), getZoomLimits() }`. The first three resolve with the new zoom; the limits are `{ minZoom: 0.1, maxZoom: 8 }`. |
| `search(term, options)` | Needs `enableSearchAPIs: true`. Resolves with a search object: `onResultsUpdate(callback)`, `next()`, `previous()`, `clear()`. `options` is `{ matchCase }`: `true` finds only text with the same capital and small letters (default `false`). Works in documents that forbid copying too (see [Copy protection](#copy-protection)). |
| `undo()`, `redo()` | Undo or redo the last change, as the toolbar's buttons do: the annotations (the reader's and your page's), or the text edits while [Edit text](#editing-text) is on. Resolve with `{ canUndo, canRedo }` after the step; when there is nothing to undo, nothing changes. |
| `print()` | Opens the browser's print dialog, as the Print button does, also when `showPrintPDF` is `false`. Resolves when the dialog closes (in most browsers). Rejects with `NOT_ALLOWED` when the document does not allow printing, and `TOO_LARGE` above 500 pages. See [printing](#printing). |
| `download()` | Saves the PDF in the browser, as the Download button does, also when `showDownloadPDF` is `false`. `downloadWithAnnotations` decides what is saved. Fires `DOCUMENT_DOWNLOAD`. |
| `setTheme(theme)` | `'system'`, `'light'` or `'dark'`, as the `theme` key of the config, after the file is open. |
| `setNightMode(enabled)` | `true` draws the pages light on dark, as the Night pages button does. |
| `openSidePanel(panel)`, `closeSidePanel()` | Open or close the side panel (`FULL_WINDOW` and `LIGHT_BOX`; other modes reject with `NOT_ALLOWED`). `panel` is `'bookmarks'` or `'thumbnails'`; without it, the panel shown last. A panel the config hides (`showBookmarks` or `showThumbnails` `false`) rejects with `NOT_ENABLED`. |

The search callback receives `{ currentResult: { pageNumber, index }, totalResults, status }`.
`index` counts from 1 over the whole document; `status` is `IN_PROGRESS` while pages are read and
`COMPLETED` after. A new search (from the API or the search box) ends the previous one: its
methods then reject with `SEARCH_ENDED`.

A viewer object belongs to one document. After `previewFile` shows another file, its methods
reject with `NO_DOCUMENT`.

### Bookmarks and attachments

```js
const bookmarks = await apis.getBookmarkAPIs();
const list = await bookmarks.getBookmarks();
// [{ id: 1, title: 'Quarterly report', pageNumber: 1, children: [] }, ...]
await bookmarks.openBookmark(list[0].id);   // true, or false when it has no page in this file

const attachments = await apis.getAttachmentAPIs();
const files = await attachments.getAttachments();
// [{ name: 'sales.csv', description, mimeType: 'text/csv', created, modified, size, pageNumber }]
const { buffer } = await attachments.getAttachmentBuffer('sales.csv');   // an Int8Array
```

- Bookmark ids number the outline depth first from 1, so they stay the same while the file is
  open. `pageNumber` is `null` for an entry that points nowhere in the file (a web link, a broken
  target).
- Attachments are the document's embedded files and its file attachment annotations.
  `pageNumber` is the page of an annotation, `null` for a document-level file. `created` and
  `modified` are `Date`s, or `null` when the file does not say. `size` is in bytes, or `null`.
- `getAttachmentBuffer(name)` takes the first attachment of that name and rejects with
  `INVALID_ARGUMENT` when there is none. It reads the file for every call: keep the buffer if you
  need it twice.

### Error codes

Other enums: `PdfViewer.View.Enum.CallbackType` (`EVENT_LISTENER`, `SAVE_API`,
`GET_USER_PROFILE_API`, `STATUS_API`), `AnnotationEvents`, `ApiResponseCode` (`SUCCESS`, `FAIL`,
`FILE_MODIFIED`).

`PdfViewer.View.Enum.ErrorCode`: `INVALID_ARGUMENT`, `FILE_NOT_FOUND` (HTTP 404 or 410),
`HTTP_ERROR` (another HTTP error; `detail.status`), `NETWORK_ERROR` (the network failed or CORS
does not let your page read the file: browsers do not say which), `NOT_A_PDF`, `TOO_LARGE`,
`PASSWORD_REQUIRED` and `WRONG_PASSWORD` (the reader closed the password prompt),
`CERTIFICATE_REQUIRED`, `ENCRYPTION_NOT_SUPPORTED`, `VIEWER_LOAD_FAILED` (the viewer did not start
in 60 seconds), `NO_DOCUMENT`, `NOT_ENABLED`, `NOT_ALLOWED`, `SEARCH_ENDED`, `CLOSED` (the viewer
was removed or the light box closed), `VIEWER_ERROR`.

### Password-protected files

The viewer asks the reader for the password, and your page never sees it; if the reader closes
the prompt, `previewFile` rejects with `PASSWORD_REQUIRED` (or `WRONG_PASSWORD` after a wrong
one). When your page already has the password, give it as `metaData.password`: the viewer opens
the file with it and does not ask. A wrong one rejects with `WRONG_PASSWORD`. The password goes to
the viewer's frame with the file. The viewer keeps it in memory while the document is open, as it
keeps one the reader typed (it reads the file again after edits), and never puts it in a message,
a log or an error.

## Annotations

With `showAnnotationTools` (full window and light box), a second toolbar shows these tools:

| Tool | How |
| --- | --- |
| Select | Select text (drag), or click an annotation to select it; drag it to move it; `Delete` deletes it. Click a selected note, text box or callout to edit its text. A selected callout shows a round handle at the spot it points to: drag it to move that spot. |
| Highlight, underline, strike-through | Drag over text. With text already selected, the button marks it at once. `Enter` on the pages marks the current search match. |
| Note | Click where the note goes, then type the comment. |
| Text box (free text) | Click, or drag a box, then type. An empty new text box is not kept. |
| Callout | Click the spot the callout points to, then click or drag where its text box goes, then type. `Esc` drops the first click. The line has an open arrow at that spot and a knee next to the box, as Acrobat draws one. Drag the box to move it: the spot stays, and the line meets the box again. An empty new callout is not kept. |
| Pen (ink) | Draw with the mouse or a pen. Each stroke is one annotation. |
| Rectangle, ellipse | Drag the shape, or click two opposite corners. |
| Line, arrow | Drag from the start to the end, or click both. The arrow has an open arrowhead at its end. |
| Polygon, connected lines | Click each point. Double-click or press `Enter` to end; `Esc` cancels. |
| Stamp | Pick a stamp (Approved, Draft, Confidential and the other standard ones) and click where it goes. On a turned page (`/Rotate`), the stamp reads upright as the page is shown. A selected stamp has a handle at each corner, which resizes it in its own shape, and a round one that turns it (it finds every 15 degrees). |
| Custom stamp | In the stamp list, **Custom stamp…** opens a dialog: choose a PNG or JPEG picture or a PDF (for a PDF, choose the page; a small preview shows it), then **Place stamp**, then click where it goes (2 inches across its longer side) or drag its box (it keeps its shape). The file is read in the browser and never uploaded. Tick **Keep it in this browser's stamp library** to find it in the stamp list again; the dialog lists the saved stamps with a delete button. An embedded viewer has no library: its origin is shared by every host page, so it keeps nothing in the browser. |

Every handle and annotation also works without dragging and without a mouse: see
[accessibility](#accessibility).

The colour buttons set the colour of the next annotation, or change the selected one (a stamp
keeps the colour of its kind).

For a rectangle, ellipse, line, arrow, polygon or connected lines, lists next to the colour
buttons set the **shape style** of the next shape of that tool, or change the selected shape:

- **Fill** (`/IC`): none, or one of the toolbar colours. It fills a rectangle, ellipse or
  polygon, and the closed line endings. A fill from the file that is not in the list shows as
  "Current fill".
- **Line style** (`/BS` with `/S /D` and `/D`): solid, dashed (`[4 3]`) or dotted (`[1 2]`).
  Another dash from the file shows as "Current dash".
- **Line start** and **Line end** (lines and connected lines, `/LE`): the ten endings of
  ISO 32000-2 Table 179. The arrow tool starts with an open arrow at the end. The shape's
  box grows to hold new endings.

Each change is one undo step. A shape from the file keeps its own fill, dash, line endings and
`/BS` until that value is changed: no defaults are added to it. A measurement (an annotation
with `/Measure`) shows no shape style and keeps its own. A file's shape moved to another page
(with `updateAnnotation`) is written there as a new annotation with its own entries, its
`/Measure` too. While a list has the focus, it keeps its letters, arrow keys and `Delete`;
`Ctrl`+`Z` and `Ctrl`+`Y` still undo and redo. Undo and redo (`Ctrl`+`Z`, `Ctrl`+`Y`) cover every annotation
change, the host page's too. The side panel's **Comments** tab lists the annotations as
threads: each reply is under the comment it answers. Click one to go to it; with a comment
selected, **Reply** adds a reply. Deleting a comment deletes its replies, as in Acrobat.

Every change is written into the document by the engine (the same `PdfAnnotationEditor` as the
Windows viewer): real annotation dictionaries with appearance streams, as an incremental update
of the file you gave. The pages are drawn from that document, so what the reader sees is what
Save writes, and Acrobat and other readers show the same annotations.

### The annotation manager

```js
const viewer = await view.previewFile(file, { enableAnnotationAPIs: true, includePDFAnnotations: true });
const manager = await viewer.getAnnotationManager();
```

`getAnnotationManager()` rejects with `NOT_ENABLED` without `enableAnnotationAPIs: true`. Every
method returns a Promise.

| Method | Result |
| --- | --- |
| `addAnnotations(list)` | Adds 1 to 1000 annotations (all or none). Resolves with them as stored: an `id` is made when you give none, the author and dates are filled in. An `id` in use rejects. |
| `getAnnotations(filter?)` | The annotations, all or those of the filter. |
| `selectAnnotation(id)` | Selects it and scrolls to it; resolves with it. |
| `unselectAnnotation()` | |
| `updateAnnotation(annotation)` | Replaces the annotation with the same `id` (its `subtype` cannot change); resolves with it. `modified` becomes now. Without a `creator`, the annotation keeps the author it has (none stays none). |
| `deleteAnnotations(filter)` | Deletes the annotations of the filter (`{}` deletes all); resolves with the deleted ones. |
| `setConfig(config)` | `{ showToolbar, showCommentsPanel, downloadWithAnnotations, printWithAnnotations, authorName }`, each optional. `authorName` is the author of the reader's new annotations (default `Guest`). |
| `exportXfdf()` | The annotations as an XFDF document (ISO 19444-1), a string. |
| `addCustomStamp(options)` | Adds a custom stamp made from a PNG or JPEG picture or from a page of a PDF; resolves with the annotation. See [custom stamps](#custom-stamps). |
| `importXfdf(xml)` | Adds the annotations of an XFDF document (the supported types; others are skipped) as one undo step; resolves with the ones added. Long texts are cut to the limits below. An annotation that is not valid here (more than 1000 quadrilaterals, off the document's pages, outside a page's media box) is skipped, with its replies, and the viewer's status line counts the skipped ones. A reply deeper than 64 levels is skipped the same way. The import is rejected as a whole with `INVALID_ARGUMENT` (a message that starts with `importXfdf: `) when the text is not XFDF, when it has more than 1000 annotations to add, or when they would take the document past its limits (10 000 annotations, or the total of points below); then nothing is added. *Changed in this version:* before, one annotation that was not valid (off the pages, for example) rejected the whole import; now it is skipped and the others are added, as in the Android app. |
| `removeAnnotationsFromPDF()` | Deletes every annotation the manager lists, as one undo step. Fires no events. |
| `startAnnotationMode(mode, { defaultColor })` | Picks a tool, as if the reader had: `highlight`, `underline`, `strikeout`, `note`, `freetext`, `callout`, `ink`, `square`, `circle`, `line`, `arrow`, `polygon`, `polyline`, `stamp`, or `shape` (a rectangle, as `square`). `defaultColor` (`#RRGGBB`) is the tool's colour. `ANNOTATION_MODE_STARTED` fires. Rejects with `INVALID_ARGUMENT` for another mode, and with `NOT_ALLOWED` when annotations cannot be changed or for a text markup tool while text selection is off. Adobe's `cursor`, `fontSize` and `strokeWidth` options are accepted and not used yet. |
| `endAnnotationMode()` | Back to the select tool; `ANNOTATION_MODE_ENDED` fires. |
| `registerEventListener(handler, { listenOn })` | See [annotation events](#annotation-events). |

A filter is `{ annotationIds: ['id1', …], pageRange: { startPage, endPage } }` (pages from 1),
each part optional. `getAnnotations` also takes `includeCustomStampData: true` (see
[custom stamps](#custom-stamps)). Changes reject with `NOT_ALLOWED` when the file was opened with
`hasReadOnlyAccess` or the document forbids annotations (its permissions, or a
[signature](#signed-and-certified-files)), and with `INVALID_ARGUMENT` (and a message that
says what) for an annotation that is not valid.

### Annotation JSON

Close to the Adobe PDF Embed API's format (W3C Web Annotation style):

```js
{
  id: 'b1c3…',                       // 1 to 200 characters; made when missing
  type: 'Annotation',
  motivation: 'highlighting',        // 'highlighting' for text markup, 'commenting' for the others (written by the viewer)
  bodyValue: 'The comment',          // the text: note, free text, or the comment of a markup; at most 10 000 characters
  target: {
    source: 'report-q3',             // metaData.id, else the file name (written by the viewer)
    selector: {
      node: { index: 0 },            // the page, counted from 0
      subtype: 'highlight',          // highlight, underline, strikeout, note, freetext, ink, square, circle,
                                     // line, polygon, polyline, stamp
      boundingBox: [x1, y1, x2, y2], // the annotation's /Rect (a callout's: its text box)
      quadPoints: [x1, y1, x2, y2, x3, y3, x4, y4, …],  // text markup: 8 numbers per line
      inkList: [[x, y, x, y, …], …], // ink: one array per stroke
      vertices: [x1, y1, x2, y2, …], // line: its two points (/L); polygon (3 or more), polyline (2 or more): /Vertices
      lineEndings: ['None', 'OpenArrow'],  // line and polyline: the start and end (/LE, see below)
      callout: [x1, y1, x2, y2, x3, y3],   // freetext: a callout's line (/CL), the spot it points to first (see below)
      calloutEnding: 'OpenArrow',    // freetext with callout: the ending at that spot (/LE); default OpenArrow
      stampName: 'Approved',         // stamp: its /Name (see below)
      strokeColor: '#FFD400',        // the line colour; the text colour of free text
      fillColor: '#CCE5FF',          // inside of square, circle and polygon; closed line endings; free text background (optional)
      dashPattern: [4, 3],           // square, circle, line, polygon, polyline: dash and gap lengths in points (optional, see below)
      strokeWidth: 2,                // ink, square, circle, line, polygon, polyline, the free text border (0 to 100)
      opacity: 1,                    // 0 to 1
      fontSize: 12,                  // free text, 4 to 144
    },
  },
  creator: { type: 'Person', name: 'Ada' },
  created: '2026-10-26T10:00:00Z',  // ISO 8601; made when missing
  modified: '2026-10-26T10:05:00Z',
}
```

**Coordinates are PDF points in the page's user space: the origin is the lower-left corner of
the page's coordinate system (usually the lower-left corner of the page) and y goes up**, as in
the PDF file and in Adobe's API. The page's `/Rotate` is not applied. (`gotoLocation` takes
points from the top-left of the page as shown.) `quadPoints` give each quadrilateral as
upper-left, upper-right, lower-left, lower-right. For markup, `boundingBox` can be left out
(the box around `quadPoints`); for ink too (the box around the strokes), and for lines,
polygons and polylines (the box around `vertices`, grown to hold the line endings and cut to
the page).

`lineEndings` are names of ISO 32000-2 Table 179: `None`, `Square`, `Circle`, `Diamond`,
`OpenArrow`, `ClosedArrow`, `Butt`, `ROpenArrow`, `RClosedArrow`, `Slash`. `stampName` is one
of `Approved`, `SBCompleted`, `Confidential`, `Draft`, `Final`, `ForComment`, `ForPublicRelease`,
`SBInformationOnly`, `NotApproved`, `NotForPublicRelease`, `SBPreliminaryResults`, `Received`,
`SBReviewed`, `SBRevised`, `SBVoid`, `Expired`, `TopSecret`, `AsIs`, `Experimental`, `Sold`,
`Departmental`; the engine draws the stamp with its label in the colour of its kind.

`dashPattern` makes the line of a square, circle, line, polygon or polyline dashed (`/BS /S /D`
with this `/D`): 1 to 16 numbers from 0 to 1000, not all 0. The toolbar's presets are `[4, 3]`
(dashed) and `[1, 2]` (dotted). The viewer gives it only for a dashed shape, with the file's
numbers as they are (not rounded).

- `addAnnotations`: leave it out, or give `null` or `[]`, for a solid line.
- `updateAnnotation`: **leave it out to keep the shape's dash** (so a page written before
  `dashPattern` existed does not change it). Give `null` or `[]` to make the line solid. A dash
  within 0.1 % of the current one is not a change: a file's shape then keeps its own `/D`.
  `updateAnnotation` replaces the other values, so give the `fillColor` and `lineEndings` that the
  shape should keep.
- A measurement (`/Measure`) keeps its fill, dash and line endings: values given for them are
  ignored, and no error is returned.
- A polygon has no line endings: `lineEndings` given for one are ignored.

A **callout** is a `freetext` annotation with `callout` (ISO 32000-2 12.5.6.6: `/IT /FreeTextCallout`,
`/CL`, `/LE` and `/RD`):

```js
{ type: 'Annotation', motivation: 'commenting', bodyValue: 'Check this total',
  target: { selector: { node: { index: 0 }, subtype: 'freetext',
    boundingBox: [300, 600, 450, 640],  // the text box
    callout: [120, 700],                // the spot it points to: the viewer adds the knee and the end
    calloutEnding: 'OpenArrow', strokeColor: '#E5484D', fontSize: 12 } } }
```

- `boundingBox` is the **text box**. The viewer writes the `/Rect` around the box and the line,
  and `/RD` for the box inside it, as Acrobat does.
- `callout` is the line: `[x, y]` (only the spot it points to: the viewer lays out a knee and
  the end on the middle of the box's side that faces the spot), or the line's points
  `[x1, y1, x2, y2]` or `[x1, y1, x2, y2, x3, y3]` (the spot first, the point on the box last).
  `getAnnotations` always gives the full line. Every point must be on the page.
- `calloutEnding` is one of the `lineEndings` names (default `OpenArrow`). `strokeColor` is
  the text, border and line colour; `strokeWidth` (above 0) the border and line width.
- `updateAnnotation` replaces the whole annotation: give `callout` again (as `getAnnotations`
  gives it), or the callout becomes a plain text box. When you move `boundingBox` and give the
  line back unchanged, the spot it points to stays and the viewer lays out the knee and end again.
- `exportXfdf` and `importXfdf` keep callouts as Acrobat writes them: `<freetext>` with
  `callout`, `head`, `intent="FreeTextCallout"` and `fringe`.

A **reply** answers another annotation (a note with `/IRT`, ISO 32000-2 12.5.6.4). It has no
selector: its `target` is the `id` of the annotation it answers, and it takes that one's page:

```js
{ id: 'r1', type: 'Annotation', motivation: 'replying', bodyValue: 'Agreed.',
  target: 'b1c3…', creator: { type: 'Person', name: 'Bo' }, created, modified }
```

A reply can answer a reply, up to 64 levels. What a reply answers cannot change with
`updateAnnotation`. `deleteAnnotations` deletes the replies of every annotation it deletes,
and resolves with them too. A reply is written with an empty appearance, so other readers list
it in their comments and do not draw a second note on the page.

A **review status** is a reply with a `status` object. The reader sets one in the viewer's comments panel (select a comment, then pick its status). Acrobat, the desktop app, this viewer and the Android app write a status as a hidden reply with `/State` and `/StateModel` (Accepted, Rejected, Cancelled, Completed or None in the `Review` model):

```js
{ id: 's1', type: 'Annotation', motivation: 'replying', bodyValue: 'Accepted set by Bo',
  target: 'b1c3…', status: { state: 'Accepted', stateModel: 'Review' }, creator, created, modified }
```

`getAnnotations` returns statuses with their `status` object. Keep them out of the replies that your page shows. The latest status by `created` is the comment's status, and `None` clears it. Give the `status` object back unchanged with `addAnnotations` or `updateAnnotation`. `state` and `stateModel` are each 1 to 64 characters. A status stays a status: `updateAnnotation` refuses to turn a status into a plain reply, or a reply into a status.

*Changed in this version:* before, statuses in a file were not read. They now come with their `status` object.

Every value is checked: types, string lengths, colours (`#RRGGBB`), finite numbers, and the
geometry: on a page of the document and inside its media box (2 points of tolerance plus the
line width). Limits: 1000 annotations per call, 10 000 per document, 1000 quadrilaterals per
markup, 100 strokes and 10 000 points per stroke (50 000 points) per ink annotation, 10 000
vertices per polygon or polyline, and **1 000 000 ink, quadrilateral and vertex points per
document** (a quadrilateral has 4), counted when
annotations are added and when an update makes one larger: past it, `INVALID_ARGUMENT`. Texts:
`bodyValue` 10 000 characters, `creator.name` 256.

XFDF (`importXfdf`) is read as a stream: no DTD, no external entities, at most 8 MB of text,
**100 000 elements** and 64 attributes per element (past them, `INVALID_ARGUMENT`); unknown
elements are skipped without being built. Its texts are cut to the same limits as the
annotation JSON (title, subject and name 256 characters, contents 10 000), so one long field
does not refuse the whole import. A dash pattern must have 1 to 16 numbers, none negative and
not all zero, else it is `[3]`. Lines, polygons and polylines need finite points (a polygon or
polyline with more than 10 000 vertices is skipped, not cut); a line ending name that is not
in Table 179 is read as `None`. A reply's `inreplyto` names the annotation it answers: one of
the same import (before or after it), else one the document has. A reply whose parent is in
neither, and an annotation with `inreplyto` that is not a note reply (a group member, for
example), is added on its own. `exportXfdf` names a parent that has no `/NM` (`obj-<number>`),
so its replies keep their thread.

The file's annotations of these types are managed with `includePDFAnnotations` (not hidden
ones or other types: links, carets, file attachments, form fields and the like stay as they
are). Replies are managed when they are notes and their `/IRT` chain reaches a managed
annotation within 64 levels; a chain that loops, a group member (`/RT /Group`) and a reply of
another type stay as they are. A stamp from the file keeps its own appearance when it is moved.
Their `id` is their `/NM`, or `pdf-<page>-<index>` when they have none. New and changed
annotations are written with `/NM` set to their `id`, so ids survive a save.

### Custom stamps

A custom stamp is a `/Stamp` named `Custom` whose appearance draws a picture or a page of a PDF
as a form XObject, as the desktop app writes one: a PDF page stays vector content, a JPEG is
embedded as it is, and a PNG is embedded losslessly with its transparency. It reads upright on a
turned page, and Acrobat and the desktop app draw it from that appearance.

```js
const response = await fetch('/signature.png');
const stamp = await manager.addCustomStamp({
  data: await response.arrayBuffer(),   // an ArrayBuffer, a typed array or a Blob: PNG, JPEG or PDF
  pageNumber: 1,                        // the page to stamp, from 1 (default 1; null too)
  boundingBox: [72, 72, 216, 144],      // optional: the box it is fitted in (PDF points), keeping its shape
  sourcePage: 1,                        // a PDF's page to stamp, from 1 (default 1; null too)
});
// stamp.target.selector: { subtype: 'stamp', stampName: 'Custom', customStamp: true, boundingBox, … }
```

- Without `boundingBox` the stamp is centred on the page, 2 inches across its longer side; a box
  smaller than 8 points either way places it so on the box's corner. A larger box gets the
  largest stamp of its shape, centred in it. The stamp is kept on the page.
- `data` is checked as untrusted input: at most 20 MB for a PDF and 10 MB for a picture, at most
  12 million pixels and 10 000 pixels a side. A picture is decoded (a damaged one is rejected);
  one of more than 4 million pixels is decoded smaller, keeping its shape. A JPEG that is upright
  is embedded as it is, without its metadata (EXIF, comments); a JPEG turned by its EXIF
  orientation is decoded and turned. A PDF that is encrypted, is not a PDF, or has no such
  `sourcePage` is rejected. Only the page's content and resources are kept: not its annotations,
  page actions, metadata or the file's document information. Nothing copied carries an action, a
  script or a link to another file. A stamp placed many times is one copy in the file. A
  document's custom stamps, with those that undo and redo can bring back, hold at most 48 MB
  together. Each case rejects with `INVALID_ARGUMENT` and a message.
- Bytes beside any other call are dropped, and bytes over 20 MB are not taken.
- `getAnnotations` gives a custom stamp with `subtype: 'stamp'`, `stampName: 'Custom'` and
  `customStamp: true` (other stamps have `customStamp: false`). It does not give the picture or
  page unless you ask: with `getAnnotations({ includeCustomStampData: true })`, a stamp made in
  this session also has `customStampData: { kind: 'image' | 'page', mimeType: 'application/pdf', data }`,
  `data` being the one-page PDF that draws it, base64. A custom stamp read from the file
  (`customStamp: true` by its name) keeps its appearance and has no `customStampData`.
- `updateAnnotation` moves or resizes it: give it back with `stampName: 'Custom'` and a new
  `boundingBox`. It keeps what it draws, and the box is fitted to its shape (centred in the box
  given). `addAnnotations` with `stampName: 'Custom'` rejects: a custom stamp comes from
  `addCustomStamp`. Delete it and undo it as any annotation.
- The bytes travel to the viewer's frame beside the message (transferred, never uploaded).
- `exportXfdf` writes it as a stamp named `Custom` without its picture, so `importXfdf` skips it.

### Annotation events

```js
manager.registerEventListener(event => console.log(event.type, event.data),
  { listenOn: ['ANNOTATION_ADDED', 'ANNOTATION_DELETED'] });   // leave listenOn out to hear all
```

| Event | When |
| --- | --- |
| `ANNOTATION_ADDED` | The reader adds an annotation (or undoes a deletion). |
| `ANNOTATION_UPDATED` | The reader moves or changes one (colour, text, one point of a line or shape), or undo changes it back. |
| `ANNOTATION_DELETED` | The reader deletes one (or undoes its addition). |
| `ANNOTATION_SELECTED`, `ANNOTATION_UNSELECTED` | The reader selects one, or the selection ends. |
| `ANNOTATION_CLICKED` | The reader clicks one with the select tool. |
| `ANNOTATION_MODE_STARTED`, `ANNOTATION_MODE_ENDED` | The reader picks a drawing or markup tool, or leaves it. `data` is `{ mode }`: `highlight`, `underline`, `strikeout`, `note`, `freetext`, `callout`, `ink`, `square`, `circle`, `line`, `arrow`, `polygon`, `polyline`, `stamp` or `customstamp`. Switching tools ends one mode and starts the next. |
| `ANNOTATION_COUNT` | `data` is `{ count }`, the annotations `getAnnotations()` lists (replies too): once after `getAnnotationManager()`, then each time the reader adds or deletes. |

For the other events `event.data` is the annotation (the JSON above). Events report what the reader does; the
manager's own calls do not fire them, so a page that keeps annotations on its server gets no
echo of its own changes.

## Saving (SAVE_API)

```js
view.registerCallback(PdfViewer.View.Enum.CallbackType.SAVE_API,
  async (metaData, content, options) => {
    await fetch('/api/files/' + metaData.id, { method: 'PUT', body: content });   // your server
    return { code: PdfViewer.View.Enum.ApiResponseCode.SUCCESS, data: { metaData } };
  },
  { autoSaveFrequency: 0, enableFocusPolling: false, showSaveButton: true });
```

Register it before `previewFile` (or after: it applies to the open document). With it, the
viewer shows a **Save** button (`showSaveButton`, default `true`), and saves when the reader
presses it or `Ctrl`+`S`, every `autoSaveFrequency` seconds (0, the default, is never; at most
86400) when something changed, and, with `enableFocusPolling: true`, when the viewer loses the
focus (the reader goes back to your page) with changes not saved.

- `metaData` is `{ fileName, id }`. `content` is an `ArrayBuffer`: the PDF with the reader's
  annotations and form data, as an incremental update of the file you gave (earlier revisions
  and their signatures stay as they were). It is transferred to your page, not copied.
- `options` is `{ reason }`: `button`, `shortcut`, `autosave` or `focus`.
- Resolve with `{ code: 'SUCCESS' }` and the viewer shows "Saved" and counts the document as
  saved (the version it posted: changes made while your callback ran stay unsaved); anything
  else (`FAIL`, a throw, a rejection) shows "The file was not saved." and keeps the changes as
  unsaved. `data.metaData.fileName` renames the file in the viewer.
- One save runs at a time. The button, `Ctrl`+`S`, autosave and focus polling do not start a
  second one while a save waits for the changes to be written or for your answer, and the SDK
  calls your callback for one save after another (never two at once), so an older, slower save
  cannot finish after a newer one. A save stays in flight until your callback answers or the
  viewer closes: after 120 seconds the viewer only says "Still saving…".
- If the viewer cannot write the reader's latest changes into the document, it shows an error,
  keeps the changes as unsaved and does not call your callback: it never posts a file without
  the changes it shows.

*Changed in 0.6:* the Save button shows once there are changes to save (Adobe's default); before,
it was always shown. `showDisabledSaveButton: true` in the [config](#config) shows it, disabled,
before then.

Without a `SAVE_API` callback, `Ctrl`+`S` downloads the annotated document (when
`showDownloadPDF` is on). Nothing is sent anywhere but to your callback.

## The user profile (GET_USER_PROFILE_API)

```js
view.registerCallback(PdfViewer.View.Enum.CallbackType.GET_USER_PROFILE_API, () =>
  Promise.resolve({
    code: PdfViewer.View.Enum.ApiResponseCode.SUCCESS,
    data: { userProfile: { name: 'Ada Lovelace', firstName: 'Ada', lastName: 'Lovelace', email: 'ada@example.com' } },
  }));
```

Register it before `previewFile`. The SDK asks it once for each file it opens, and the name
(`name`, else `firstName` and `lastName`) becomes the author of the reader's annotations and
replies. The viewer gets the name only: the email and other fields stay in your page. A callback
that fails, throws or takes more than 10 seconds leaves the author as `Guest`, and the file opens
anyway. The annotation manager's `setConfig({ authorName })` still changes it afterwards.

## File status (STATUS_API)

```js
view.registerCallback(PdfViewer.View.Enum.CallbackType.STATUS_API,
  async (metaData) => {
    const file = await (await fetch('/api/files/' + metaData.id + '/status')).json();   // your server
    return file.changedBy
      ? { code: PdfViewer.View.Enum.ApiResponseCode.FILE_MODIFIED, data: { modifiedBy: { name: file.changedBy } } }
      : { code: PdfViewer.View.Enum.ApiResponseCode.SUCCESS };
  },
  { filePollFrequency: 10, keepPolling: false });
```

While a file is open, the SDK calls it every `filePollFrequency` seconds (1 to 86400, default
10), one call at a time, with the `metaData` you gave `previewFile`. Answer `FILE_MODIFIED` when
someone else changed the file: the viewer shows a banner, "Grace changed this file after you
opened it. Saving now may overwrite their changes." (`modifiedBy.name`, when you give one), and
the polling stops unless `keepPolling` is `true`. Any other answer, or a failure, keeps polling.
It stops when the file is closed or another one is opened.

## Forms

With `enableFormFilling` (and unless `hasReadOnlyAccess`), the reader fills the document's
AcroForm fields: text (single and multi-line, password, maximum length), check boxes, radio
buttons, combo boxes and list boxes. Read-only fields, push buttons and signature fields are
not filled. A value goes to the engine, which writes it with a new appearance and runs the
form's calculations, formats and validations as the Windows viewer does: the standard Acrobat
functions (`AFSimple_Calculate`, `AFNumber_Format`, `AFRange_Validate`, …) and simplified
field notation are recognised, **never run: document JavaScript is never executed**. A value
that a validation refuses is not kept, and the viewer says why. Saving (SAVE_API, or Download
with `downloadWithAnnotations`) writes the values into the PDF. XFA forms are not supported.

Values are checked as the reader enters them: a combo box (unless it is editable) and a list
box take only their options (export value or display text), a text field takes at most its
`/MaxLen` characters (a single-line field loses line breaks), every value at most 10 000
characters, and at most 10 000 fields change at once. A refused value is not kept, and the viewer
shows why. The web viewer and the Android app check values with the same code (`ViewerEditSession`).

### Form APIs

```js
const forms = (await viewer.getAPIs()).getFormAPIs();
const fields = await forms.getFields();
await forms.setFieldValues({ 'person.name': 'Ada Lovelace', country: 'IN', fruit: ['Apple', 'Cherry'] });
const json = await forms.exportFormData('json');   // '{ "person.name": "Ada Lovelace", … }'
```

| Method | Result |
| --- | --- |
| `getFields()` | The fields (not push buttons or signatures): `{ name, type, value, defaultValue, readOnly, required, pages }`, and by type `options: [{ value, label }]` (combo and list boxes), `states` (a check box or radio button's on states), `multiline`, `password`, `maxLength`, `multiSelect`, `editable`, `tooltip`. `type` is `text`, `checkbox`, `radio`, `combobox` or `listbox`; `value` is an array for a list box, and `Off` for a check box or radio button that is not on. Names and texts are the document's. |
| `setFieldValues(values)` | Sets fields by full name: a string, or an array of strings for a list box; a check box or radio button takes one of its `states` or `Off`, a combo or list box an option's `value`. All or none: a field the form does not have (or that is hidden), a read-only field, or a value the field does not take rejects with `INVALID_ARGUMENT` naming the field, and nothing changes. A text longer than the field's `maxLength` is cut, as when the reader types it. Resolves with `{ changed }` once the values are written and the form's calculations run. A value the field's own validation (`AFRange_Validate`, …) refuses goes back and rejects the call. |
| `resetForm(names?)` | Every field, or those named, that is not read-only goes back to its default (`defaultValue`, or empty / off), as a reset button does. Resolves with `{ changed }`. |
| `exportFormData(format?)` | The values of every field: `'xfdf'` (the default; ISO 19444-1) or `'json'` as a string, `'fdf'` as an `ArrayBuffer`. The JSON is one object, each field's name to its value, as `setFieldValues` takes it. XFDF and FDF are as the Windows viewer exports them, and Acrobat imports them. |
| `importFormData(data)` | XFDF, FDF or JSON (told apart by how the data starts), as a string, `ArrayBuffer`, typed array or `Blob`, at most 16 MB. Fields the form does not have and values a field does not take are skipped: resolves with `{ changed, unknownFields, refusedFields }`. Data that is not one of the three rejects with `INVALID_ARGUMENT`. |

Reading works in every embed mode. Changes need form filling: they reject with `NOT_ALLOWED`
when `enableFormFilling` is off (the default in sized container and in line), the file was opened
with `hasReadOnlyAccess`, or the document forbids it (its permissions or a
[signature](#signed-and-certified-files)). At most 10 000 fields change in one call. The changes
are the reader's to save, as their own are: SAVE_API, or Download with `downloadWithAnnotations`.

### Signed and certified files

The viewer follows Acrobat's rules for a file with signatures, so that its changes never
break them silently:

| The file | Annotations | Form filling |
| --- | --- | --- |
| Certified, DocMDP `P=1` (no changes) | No | No |
| Certified, `P=2` (form filling and signing) | No | Yes |
| Certified, `P=3` (also annotations) | Yes | Yes |
| Signed, not certified | Yes | Yes |
| Signed (or certified) and damaged, so that a save would rewrite the whole file | No | No |

When changes are allowed, the viewer tells the reader once, at the first change, that
changes are added as a new revision: existing signatures stay valid, but they show that the
document was modified after signing. Saves are incremental updates, so the signed bytes stay
as they were (they are a prefix of the saved file). When changes are not allowed, the viewer
says why, the tools stay hidden, and the annotation manager's changes reject with
`NOT_ALLOWED`. `getPDFMetadata()` reports `isSigned` and `certificationLevel`. The viewer does
not check signatures (the Windows viewer does).

## In the viewer

- **Text selection:** drag with the mouse or a pen over a page, double-click for a word,
  `Ctrl`+`A` for the page, `Ctrl`+`C` to copy. One page at a time. Touch scrolls.
- **Search** with the box in the toolbar, the results in the side panel (full window).
- **Thumbnails** and the **outline** in the side panel. Night pages (inverted colours).
- The same engine as the Windows viewer: see the [web viewer's limits](https://github.com/ramanacr/pdf-viewer/tree/main/src/PdfViewer.Web#limits)
  (fonts a PDF does not embed, CMYK JPEG images, certificate encryption).

### Editing text

With `enableTextEditing: true` (full window and light box), the toolbar has an **Edit text**
button. The reader double-clicks a paragraph and types; a click elsewhere, Done or `Ctrl`+`Enter`
writes the edit, and Esc drops it. Each edit written fires `TEXT_EDITED`, and so do the toolbar's
Undo and Redo of one, as well as `undo()` and `redo()` from your page while Edit text is on.

- Edits are part of the document: [`SAVE_API`](#saving-save_api), `download()` with
  `downloadWithAnnotations: true`, and printing with `printWithAnnotations: true` take them.
- The button is disabled for a file opened with `hasReadOnlyAccess: true`, one whose
  permissions forbid changes, a certified one, and one read by ranges until all of it has arrived
  (its tooltip says why).
- The editor uses the document's fonts where they have the characters, and the bundled Liberation
  fonts otherwise. It is the same editor as in the web demo, with the same limits.

### Printing

Print renders every page to a 150 dpi image and prints the images through a hidden frame. The
printout is a picture of each page: text is sharp enough to read but not as crisp as a PDF
application's print, and it cannot be selected. Every sheet has the size of the first page.
Documents of more than 500 pages are not printed from the browser: download them and print them
from a PDF application.

## Security and privacy

- **Isolation.** The viewer runs in an `iframe` with
  `sandbox="allow-scripts allow-same-origin allow-downloads allow-modals"`: scripts (the engine),
  its own origin (its files and fonts), downloads (Download) and modal dialogs (Print). It cannot
  navigate your page, open pop-ups or submit forms, as long as it has another origin than your
  page (see [Same-origin viewer](#same-origin-viewer)).
- **Messages.** The two sides talk only by `postMessage`, with a versioned protocol
  (`{ protocol: 'pdfviewer-embed', version: 1, type, ... }`):
  - The SDK accepts messages only from its own frame (`event.source`) and the viewer's origin
    (`event.origin`), and posts only to that origin.
  - The frame's URL carries your page's origin (`?embed=1&mode=…&origin=…`). The viewer accepts
    messages only from its parent window and that origin, and posts only to that origin. If
    another site frames the viewer and names your origin, the browser delivers nothing to it.
    With `fontBaseUrl`, the URL also has `&fonts=/path/`: the viewer takes it only as a plain
    absolute path on its own origin (`EmbedFrame.ParseFontBase`), never as another host.
  - The viewer checks every message (`EmbedProtocol` in `src/PdfViewer.Web.Engine/Embed`, with
    unit tests): unknown protocols, versions and types are ignored; bad arguments are refused
    with a code.
  - The file goes to the viewer as a transferred `ArrayBuffer`, and a saved file comes back the
    same way, only to the SAVE_API callback.
  - Annotations, filters, XFDF and save results from your page are untrusted data to the viewer:
    every value is checked for type, length and range (see [annotation JSON](#annotation-json)),
    and an XFDF document is read as a stream without a DTD or external entities, with element,
    attribute and length limits.
  - A message longer than 2 MB of JSON (the file's bytes do not count) is refused with
    `INVALID_ARGUMENT` before it is parsed.
  - Range loading (see [large files](#large-files)): the viewer lists `range` in the `features`
    of its `ready` message, and the SDK uses range loading only then. A `fetchRange` request
    carries only numbers (`file`, `requestId`, `start`, `end`), never a URL. The SDK serves it
    only for the file it opened last, only for a new request id, only for whole numbers inside
    the file with `end - start` at most 4 MB, and only while fewer than 6 requests wait; it
    fetches the bytes from the URL or `linearizationInfo` you gave. The viewer checks each
    answer: the request must be waiting, of that file, with exactly the bytes asked for.
- **No storage.** The embedded viewer keeps nothing in the browser's storage (the stand-alone
  demo keeps its theme and side-panel choice).
- **No telemetry, no uploads.** The viewer requests only its own files (the app, and fonts when
  a page needs them). Document JavaScript is never run.

### Same-origin viewer

The sandbox of the frame keeps the viewer apart from your page only when the two have different
origins. With `allow-scripts allow-same-origin` on the same origin, the viewer's scripts could
reach your page (its DOM, cookies and storage), so a fault in the viewer would be a fault in your
page. The viewer needs both flags: it runs WebAssembly and loads its own files and fonts.

When the viewer has the origin of your page, the SDK writes one warning to the console. The
examples on this site do this: they load the viewer from `/pdf-viewer/demo/` on the same origin.
For production, serve the viewer from another origin, for example a subdomain
(`https://pdf.example.com` for pages on `https://www.example.com`), and make the SDK refuse a
same-origin viewer:

```js
new PdfViewer.View({ divId: 'viewer', baseUrl: 'https://pdf.example.com/', isolation: 'require' });
```

With `isolation: 'require'`, the constructor throws a `PdfViewerError` with the code
`INVALID_ARGUMENT` when the origins are the same.

### Who can frame the viewer

Any site can put the viewer in a frame. The viewer still talks only to the origin that its frame
URL names, and the browser delivers its messages only to that origin, so another site gets only
the files that it sends itself. But it can show them under the viewer's address, and it can lay
its own content over the frame (clickjacking).

A Content-Security-Policy `<meta>` tag cannot set `frame-ancestors` (browsers ignore it there), and
GitHub Pages cannot send response headers. If you host the viewer, send this header with the
viewer's `index.html`, and name the sites that may embed it:

```
Content-Security-Policy: frame-ancestors https://www.example.com https://intranet.example.com
```

For example, in nginx:
`add_header Content-Security-Policy "frame-ancestors https://www.example.com" always;`.
The header adds to the `<meta>` policy of `index.html`; the browser applies both.

For the public demo on this site, the impact is low: it has no accounts, no cookies and no stored
documents, it shows only the files that the embedding page sends, and it is open source, so anyone
can host the same viewer anyway.

### Copy protection

A PDF can forbid copying its text. In such a document:

- `getSelectedContent()` rejects with `NOT_ALLOWED`.
- `Ctrl`+`C` copies nothing, and no `TEXT_COPY` event is sent.
- Search still works, from the search box and from `search()`, as in Adobe Acrobat, which allows
  search in copy-protected documents. `search()` gives your page only page numbers and counts, not
  the text of the document.

## Browser support

Browsers with WebAssembly SIMD and exception handling: current Chrome, Edge, Firefox and
Safari. Every change to the viewer is tested in Chromium, Firefox and WebKit (Safari's engine),
all three on Linux. Firefox and WebKit are tested with pages drawn on the main thread and in a
worker. Safari itself, on a Mac, an iPhone or an iPad, is not tested yet.

## Accessibility

The viewer was reviewed against WCAG 2.2, levels A and AA, in December 2026: with axe-core in the
light and dark themes and on a phone-sized screen, and by hand with the keyboard. It was not yet
tried with a screen reader by a person who uses one, and this is not a certificate of conformance.

- **Reading:** the text of the pages in view is given to screen readers, line by line, in the
  order the engine reads it. A scanned page has no text, and is announced by its number only.
- **Keyboard:** everything but freehand drawing and selecting part of a text works with the keys.
  Pick a tool, move to the pages with `Tab`, and press `Enter`: the tool is used in the middle of
  the page in view, and the new annotation has the focus. A highlight, underline or
  strike-through marks the selected text (`Ctrl`+`A`), else the current search match.
- **Annotations and handles:** `Tab` reaches each annotation; `Enter` selects it, and its handles
  come next. The arrow keys move the annotation, a point of a line or polygon, or the spot of a
  callout; at a stamp's corner Right and Up make it larger; at its round handle Right and Down
  turn it clockwise. `Shift` takes steps ten times as large. The steps of one go are one undo step;
  `Esc` gives them up.
- **Without dragging:** click a handle, then its new place. **Move the annotation** in the toolbar
  does the same for the whole annotation. Shapes and lines take two clicks.
- **One-letter shortcuts** (`N`, `J`, `I` and the like) work only while the pages have the focus.
- **Limits:** the headings, lists, tables and alternative texts of a tagged PDF are not given to
  screen readers, only the text; the language of the document is not announced.

## Limits

| | |
| --- | --- |
| First load | The viewer is about 5.6 MB with Brotli, about 6.6 MB with gzip (GitHub Pages), then cached by the browser. |
| File size | 512 MB. |
| Pages | Drawn one at a time on the main thread, in strips; a heavy page's interpretation still blocks the viewer for a moment (see [responsiveness](#responsiveness)). |
| Loading | By ranges when the server allows it (see [large files](#large-files)); otherwise the whole file is read before the first page shows. While a ranged file loads, calls that need all of it wait. |
| Selection | One page at a time; dragging does not scroll. |
| Annotations | The types above (callouts and custom stamps too), replies and review statuses; no carets or file attachments yet; the API resizes a custom stamp but does not turn stamps. Each change writes the document again from the file as opened: on a very large file a change takes a moment. Undo: 100 steps, annotations only (form fields have the browser's own undo while typing). |
| Forms | AcroForm only (no XFA); no document JavaScript, so custom scripts do nothing; free text and stamps embed the bundled Liberation Sans. Simplified field notation nested deeper than 64 levels is not calculated. |
| Language | The viewer is in English, German, Spanish, French, Japanese or Portuguese (`locale`). The translations have not been reviewed by native speakers. The names on standard stamps, the names of some errors and a few rare messages stay in English. |

## Responsiveness

Blazor WebAssembly runs .NET on the browser's main thread, so the work of a page (interpreting
its content into a display list, then drawing it with Skia) blocks input while it runs. The
viewer keeps scrolling responsive this way:

1. Pages are drawn in horizontal strips of about 256 K pixels, with a yield to the browser
   between strips (`ViewerDocument.RenderPageInStripsAsync`).
2. A page that leaves the view, or a zoom or night-mode change, stops its remaining strips; the
   display list stays cached, so the page costs only its drawing when it comes back.
3. While the view scrolls, no new page or thumbnail starts; work starts when the view has rested
   for 120 ms. Pages nearest the current one go first.

Measured in headless Chrome (viewer frame, `PerformanceObserver` long tasks over 50 ms, while a
script scrolls 350 px every 100 ms for 4 s), 40 generated pages with an image and thousands of
filled rectangles each:

| Pages | Before: long tasks while scrolling | After | Scroll-tick delay, 90th percentile: before → after |
| --- | --- | --- | --- |
| 3,000 rectangles (interpret 170 to 370 ms, draw 120 to 230 ms per page) | 13 to 14, 5.7 to 6.1 s in all, longest 0.57 s | 5 to 6, 1.0 to 1.1 s in all, longest 0.44 s | 0.39 to 0.43 s → 0.02 to 0.04 s |
| 15,000 rectangles (interpret 750 to 940 ms, draw 390 to 460 ms) | 12 to 13, 17 to 22 s in all, longest 2.0 s | 6, 2.4 s in all, longest 1.0 s | 1.8 to 1.9 s → 0.03 to 0.04 s |

What remains: the interpretation of one page is one task (here up to 1 s), when it runs.

**Not possible on GitHub Pages (or any host that cannot send headers):**

- **.NET multithreading** (`WasmEnableThreads`, still experimental in .NET 9) needs
  `SharedArrayBuffer`, so the page must be cross-origin isolated with the response headers
  `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy: require-corp`.
  GitHub Pages cannot send response headers, and an embedded viewer would also need the host page
  to be isolated (or to frame it with `allow="cross-origin-isolated"`).
- **A second .NET runtime in a Web Worker** needs no headers. The viewer has one, as an option:
  see the next section.

### Rendering in a worker

With `renderInWorker: true` (or `index.html?renderInWorker=1` for the viewer on its own), the
pages in view are interpreted and drawn by a second, render-only .NET runtime in a dedicated Web
Worker. The viewer's own runtime keeps the text, search, selection, annotations, forms,
thumbnails and printing.

```js
const view = new PdfViewer.View({ divId: 'viewer', renderInWorker: true });
```

- **Same-origin viewer:** a frame of your page's origin runs on your page's thread. Without the worker,
  your whole page stops responding while the viewer draws a heavy page: up to 11 s was measured
  with large files, against 1.4 s with the worker. The SDK writes one console warning when
  the viewer has your page's origin and `renderInWorker` is not set. Browsers can also run a viewer on another
  subdomain of your site in your page's process, with the same effect.
- **Measured** in headless Chrome, engine tour, zoom and scroll: total blocking time 110 to 188 ms
  on the main thread, 0 ms with the worker; the longest gap of a 10 ms timer 166 to 244 ms, against
  16 to 22 ms. The time to the first page is about the same.
- **Cost:** the worker requests the runtime's files a second time (from the HTTP cache when the
  server allows caching) and holds a second copy of the runtime and of the document in memory.
- **Scope:** the worker draws complete, unencrypted files with the bundled fonts. Files still
  loading by ranges, encrypted files and fonts lent by the host are drawn on the main thread.
- **Fallback:** while the worker starts, and when it fails, stops answering or cannot draw a page,
  the pages are drawn on the main thread as without the option.
- **Checked** in Chrome and Firefox on Windows; not yet in Safari or on a phone, so it is off by
  default.

## Headless engine

For an app that draws its own viewer: the engine opens a PDF and draws its pages into **your** canvases, with no iframe and no viewer UI. Your app owns the toolbar, the scrolling, the zoom and the text layer; the engine gives page sizes, pixels and text. The iframe viewer above is unchanged.

```js
import { createEngine } from 'pdfviewer-embed/engine';   // or ./pdfviewer-engine.mjs next to the viewer

const engine = createEngine();                     // starts nothing yet
const doc = await engine.open('/files/report.pdf', { signal });
doc.pageCount;                                     // 12
doc.pageSize(0);                                   // { width: 595.28, height: 841.89 }, in points
await doc.renderPage(0, canvas, 1.5 * devicePixelRatio, { signal });
const text = await doc.textContent(0);             // the page's text, in reading order
const lines = await doc.textItems(0);              // [{ text, x, y, width, height, angle }]
const hits = await doc.search('total');            // [{ pageIndex, rects, before, match, after }]
doc.dispose();
engine.dispose();
```

### `createEngine(options)`

| Option | Meaning |
|---|---|
| `baseUrl` | The folder of the engine files: the viewer's folder (`js/`, `_framework/`, `fonts/`). With npm, the default is the project's site; with `pdfviewer-engine.mjs` from your own copy of the viewer, the folder of that file. Use your own pinned copy in production, as for the viewer. |
| `fontBaseUrl` | A folder of the bundled fonts, on the same origin as `baseUrl`, as for the viewer ([Self-hosted fonts](#self-hosted-fonts)). |

The engine runs in a dedicated Web Worker (the viewer's render worker), so drawing never blocks the page. The worker starts at the first `open` and is stopped by `engine.dispose()`. One engine can hold several documents.

### `engine.open(source, options)`

`source` is a URL (`string` or `URL`), an `ArrayBuffer`, a typed array or a `Blob`. A URL is fetched with the page's cookies on the same origin only; `options.headers` (an object such as `{ Authorization: 'Bearer …' }`) adds request headers, and `options.withCredentials: true` sends cookies to another origin too (the server's CORS rules apply). A file above 1 MB on a server that answers range requests is read by ranges (below); `options.rangeRequests: false` reads it whole. An `ArrayBuffer` is copied, not detached. Other options: `signal` (an `AbortSignal`) and `password`. It resolves to a document:

| Member | Meaning |
|---|---|
| `pageCount` | The number of pages. |
| `pages` | Each page as `{ width, height, rotation }`: the size as shown, in PDF points (1/72 inch) with the page's `/Rotate` applied, and the `/Rotate` in degrees. For a file read by ranges, a page not read yet has the first page's size until it is drawn or its text is read; the array is then replaced. |
| `pageSize(index)` | `{ width, height }` of page `index` (0-based), as in `pages`. |
| `renderPage(index, canvas, scale, { signal })` | Draws page `index` into an `HTMLCanvasElement` or `OffscreenCanvas` at `scale` pixels per point (multiply by `devicePixelRatio` for a sharp page). The canvas is resized to the page's pixels; set its CSS size yourself. Resolves to `{ width, height, scale, imagesNotDrawn, textNotDrawn }`: a page larger than 4096 × 4096 pixels is drawn at a lower scale, and the last two count what is missing from it (0 for a complete page). |
| `textContent(index, { signal })` | The plain text of page `index`, in reading order. |
| `textItems(index, { signal })` | The lines of text of page `index`, in reading order: `[{ text, x, y, width, height, angle }]`. The box holds the line's characters, in points from the top-left of the page as shown (the same space as `pageSize`); multiply by your scale to place a text layer or a highlight over the canvas. `angle` is the direction of the text in degrees, clockwise: 0 for left to right, 90 for top to bottom. |
| `searchPage(index, term, options)` | The matches of `term` on page `index`: `[{ pageIndex, rects, before, match, after }]`. `rects` are the boxes of the match (`{ x, y, width, height }`, as `textItems`), more than one when it runs over lines; `before` and `after` are the text around it on the page, for a results list. Options: `matchCase`, `wholeWord`, `signal`. The viewer's search rules apply. |
| `search(term, options)` | Every match in the document, page by page, as `searchPage` gives them. Also `onProgress(pagesSearched, pageCount)`, called after each page. An aborted `signal` stops it between pages. A term is 1 to 1000 characters. |
| `dispose()` | Closes the document and frees its memory. |

Several calls can be made at once (a render for each visible page, say); the engine runs them one at a time, in the order they were made. With a `signal`, a call that has not started is dropped when it aborts, so pages that scroll out of view cost nothing; a call in progress rejects at once with an `AbortError` and its result is thrown away.

### Large files by ranges

The engine reads a large file as the iframe viewer does (see [large files](#large-files)): it asks
for one byte (`Range: bytes=0-0`), and an answer `206` with a readable `Content-Range` turns range
loading on for a file above 1 MB. The worker then asks for the end of the file and, as each page is
drawn, that page's objects; the engine fetches each range from the URL given to `open` (with the
same headers and credentials) and checks that it is exactly the bytes asked for. The worker names
bytes, never a URL. A server without ranges, a file of 1 MB or less, or a `Content-Range` that a
server on another origin does not expose: the file is read whole. The server requirements are the
viewer's: one-range requests answered with `206`, and for another origin, CORS that exposes
`Content-Range`.

`renderPage` and `textItems` need only the page's own bytes. `textContent`, `searchPage` and
`search` read the rest of the file first, once, in the background of that call. A range that fails
(network, HTTP error, no answer within 60 seconds) fails the call that needed it with
`NETWORK_ERROR`, and a later call asks again.

Failures are `PdfEngineError`s with a `code` from the same list as the viewer's [error codes](#error-codes) (`FILE_NOT_FOUND`, `NOT_A_PDF`, `PASSWORD_REQUIRED`, `WRONG_PASSWORD`, `VIEWER_LOAD_FAILED`, `CLOSED`, and so on). A cancelled call rejects with a `DOMException` named `AbortError`.

### Server-side rendering

Importing `pdfviewer-embed/engine` touches no browser global, so it can be imported in Angular Universal, Next.js or any server build. Call `createEngine` in the browser only (in Angular, after `afterNextRender`, or in a service used by browser code).

### Engine files on another origin

A browser starts a worker only from the page's own origin. When `baseUrl` is on another origin (the default with npm), the engine starts the worker through a one-line module (a `blob:` URL) that imports it, so:

- that server must allow CORS for the engine files (GitHub Pages, which serves the project's site, does), and
- a Content-Security-Policy on your page must allow `worker-src blob:` and `script-src`/`connect-src` for that origin.

On the same origin as your page, none of this applies.

### Angular adapter

A renderer for an Angular document viewer control that asks the app for one through an injection token (such as `STAR_DOCUMENT_RENDERER` of `@star-ng/ui`'s `star-document-viewer`): [examples/angular/pdf-engine.renderer.ts](examples/angular/pdf-engine.renderer.ts).

```ts
import { createEngine, type PdfEngine, type PdfEngineDocument } from 'pdfviewer-embed/engine';

export class PdfEngineRenderer {
    private engine: PdfEngine | null = null;
    private doc: PdfEngineDocument | null = null;

    async load(source: string | ArrayBuffer | Blob, options?: { signal?: AbortSignal }) {
        this.doc?.dispose();
        this.engine ??= createEngine();
        const doc = (this.doc = await this.engine.open(source, { signal: options?.signal }));
        return { pageCount: doc.pageCount, pageSize: (i: number) => doc.pageSize(i) };
    }
    async renderPage(index: number, canvas: HTMLCanvasElement, scale: number, options?: { signal?: AbortSignal }) {
        await this.doc!.renderPage(index, canvas, scale, { signal: options?.signal });
    }
    textContent(index: number) { return this.doc!.textContent(index); }
    dispose() { this.doc?.dispose(); this.engine?.dispose(); this.doc = this.engine = null; }
}

// app.config.ts
providers: [{ provide: STAR_DOCUMENT_RENDERER, useFactory: () => new PdfEngineRenderer() }]
```

## Versions and compatibility

Your page installs the SDK. The SDK frames the viewer from `baseUrl`, and the viewer can be newer
or older than the SDK. Each npm release is listed in the
[changelog](https://github.com/ramanacr/pdf-viewer/blob/main/packages/pdfviewer-embed/CHANGELOG.md).

The SDK and the viewer talk a versioned protocol (`PdfViewer.protocolVersion`, 1 today). These
rules hold within a protocol version:

- **A newer viewer works with every older SDK.** The protocol only grows: new methods, new
  arguments, new events, new error codes. A viewer never drops or renames a message, method,
  event or error code, or changes what one means. A test checks every viewer change against a list
  of the whole protocol (`tests/sdk/protocol-v1.json`).
- **A newer SDK needs a viewer at least as new.** An older viewer answers a method it does not
  know with `INVALID_ARGUMENT` ("Unknown method."), and does not fire newer events. Where the SDK
  can do without a feature, the viewer announces the feature when it starts, and the SDK uses it
  only then (range loading works this way).
- **Upgrade order.** If you host the viewer yourself, deploy the new viewer first, then the new
  SDK. The viewer at `https://ramanacr.github.io/pdf-viewer/demo/` is built from `main` and is
  never older than the latest SDK release.
- **A new protocol version** comes only with a new major version of the SDK. The viewer would
  then keep answering protocol 1 until SDK 2.0 at the earliest.

Until 1.0, a minor version of the SDK can still change its JavaScript API (not the protocol), and
the changelog says how. From 1.0, the JavaScript API follows semantic versioning too.

## Roadmap to 1.0

The goal of 1.0: everything the Adobe PDF Embed API offers (except analytics and the client ID,
which this SDK leaves out by design), plus what the web viewer can do, available to your page;
then a stable API. Each version below is an npm release; plans can change, and dates are not
promised. Until 1.0 a minor version can change the API, and the changelog says how.

### 0.5: foundation (released December 2026)
- Done: TypeScript types for the whole `View` API: configuration, callbacks, events, the APIs and
  the annotation JSON (see [TypeScript](#typescript)).
- Done: tests in a real browser (Chromium) of the SDK and the viewer together: each embed mode,
  the events and the APIs, run in CI (`tests/sdk/e2e`).
- Done: a [changelog](https://github.com/ramanacr/pdf-viewer/blob/main/packages/pdfviewer-embed/CHANGELOG.md)
  for the package, and a rule for which SDK versions work with which viewer (see
  [versions and compatibility](#versions-and-compatibility)).

### 0.6: the rest of the Adobe PDF Embed API (released December 2026)
Names as Adobe documents them; undocumented ones are left out.
- APIs (done): `getPageZoom`, `enableTextSelection`, `clearPageSelection`, `getBookmarkAPIs`
  (list the outline, go to an entry) and `getAttachmentAPIs` (list the files, read one).
- Events (done): `PREVIEW_PAGE_CLICK`, `HYPERLINK_OPEN`, `BOOKMARK_ITEM_CLICK`,
  `PAGES_IN_VIEW_CHANGE`, `CURRENT_ACTIVE_PAGE`, `PDF_VIEWER_OPEN`, `PDF_VIEWER_CLOSE` and
  `PDF_VIEWER_READY`, `APP_RENDERING_START`, `ANNOTATION_MODE_STARTED`, `ANNOTATION_MODE_ENDED`
  and `ANNOTATION_COUNT`; the `enableFilePreviewEvents` option.
- Callbacks (done): `GET_USER_PROFILE_API` and `STATUS_API`.
- Annotation manager (done): `removeAnnotationsFromPDF`, `startAnnotationMode` with a default
  colour, and `endAnnotationMode`. Choosing which tools the toolbar shows moves to 0.8.
- Configuration (done): `showDisabledSaveButton`, and the `CONTINUOUS` and `SINGLE_PAGE` view
  modes. `showToolsOnTextSelection` is accepted and does nothing: the viewer has no pop-up on a
  text selection.

### 0.7: forms and their data (released December 2026)
- Read and set field values from your page, and reset the form (done: `getFormAPIs`).
- An event when the reader changes a field (done: `FORM_FIELD_VALUE_CHANGED`).
- Form data in and out as XFDF, FDF and JSON (done).

### 0.8: the web viewer's tools in your page (released December 2026)
- Edit text: the web viewer's text editor, turned on by a configuration key, with an event for
  each edit (done: `enableTextEditing`, `TEXT_EDITED`).
- `undo()` and `redo()`, and `print()` and `download()` as methods (done).
- The annotation toolbar's tools chosen from your page (done: `annotationTools`).
- The theme and night pages changed after the file is open; the side panel opened, closed or set
  to bookmarks or thumbnails; search with match case (done: `setTheme`, `setNightMode`,
  `openSidePanel`, `closeSidePanel`, `search(term, { matchCase })`).
- The password of an encrypted file given by your page, instead of asking the reader (done:
  `metaData.password`).
- Headless engine: loading by ranges, text with its positions on the page, and search (done:
  `textItems`, `searchPage`, `search`, and URLs read by ranges).

### 0.9: before 1.0
- The browser tests on Firefox and on WebKit, Safari's engine, as well as Chromium (done).
- Pages drawn in a worker by default, once that is checked in Safari and on phones.
- An accessibility review against WCAG 2.2 AA, and keyboard handles for the points of lines and
  polygons (done: see [accessibility](#accessibility)).
- `locale` takes effect: the viewer's text in German, Spanish, French, Japanese and Portuguese as
  well as English (done).
- Handles to resize and turn stamps (done).

### 1.0
- The API is stable: from 1.0 on, a change that breaks working code waits for 2.0, and what is
  replaced is marked deprecated for at least one minor version first.

### Not planned for the SDK yet
The desktop app's page tools (organise pages, redaction, signing and checking signatures, OCR,
PDF/A, export to other formats) are not in the web viewer, so the SDK cannot offer them. They come
to the SDK after the web viewer has them.
