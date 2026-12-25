# Changelog

All notable changes to `pdfviewer-embed`. Versions follow [semantic versioning](https://semver.org/);
until 1.0 a minor version can change the API, and this file says how. Which SDK works with which
viewer: [versions and compatibility](https://ramanacr.github.io/pdf-viewer/sdk/#versions-and-compatibility).

Two things ship separately. The **SDK** (this package: `pdfviewer-embed.js`, `index.mjs`, the
engine and the types) is what your page installs. The **viewer** is the web app the SDK frames from
`baseUrl`. A fix in the viewer reaches every SDK version once the viewer is deployed. Entries say
which side they are on.

## Unreleased

### Added
- SDK and viewer: `locale` takes effect. The viewer's text is in German, Spanish, French, Japanese or
  Portuguese for `de`, `es`, `fr`, `ja` and `pt` (with any region), else in English. It needs this
  SDK and a viewer of the same version for the text shown before the document arrives; the rest works
  with an older SDK too.
- Viewer: handles to resize and turn the selected stamp.
- Viewer: annotations and their handles take the focus and move with the arrow keys; `Enter` on the
  pages uses the tool picked; a click on a handle, then on its new place, moves it without dragging,
  as does the toolbar's new "Move the annotation"; shapes and lines can be drawn with two clicks.
- Viewer: in Edit text, `Tab` reaches the paragraphs and `Enter` edits one.
- Viewer: the text of the pages in view is given to screen readers.

### Changed
- Viewer: the one-letter shortcuts work only while the pages have the focus (WCAG 2.1.4). The keys
  with `Ctrl`, the arrows, `Home`, `End` and `Esc` work as before.

### Fixed
- Viewer: `Tab` stays inside an open dialog; the custom stamp dialog takes the focus when it opens;
  the side panel's tabs work with the arrow keys; a search match in the dark theme has enough contrast.
- Viewer: after a text edit, selecting text on a page read before used the text from before the edit.

## 0.8.1 (2026-12-25)

### Added
- `PAGE_CONTENT_MISSING` event (`pageNumber`, `imagesNotDrawn`, `textNotDrawn`): a page was drawn
  without some of its images or text. The headless engine's `renderPage` result has the same two counts.
- `trace` on the error of a failed `previewFile` and on `PREVIEW_ERROR`: the steps done with their
  times, and the longest time the page stood still. It is also written to the console for network,
  HTTP and viewer failures, and when a file opens after the page stood still for 5 s or more. It holds
  no file name, URL or content.
- One console warning when the viewer has the page's origin and `renderInWorker` is left out: both
  then run on one thread, and a heavy page freezes the host page. `true` or `false` silences it.

### Fixed
- A time limit (60 s for an answer of the server, for the viewer's start) no longer fails a request
  whose answer arrived while the page stood still or the computer slept.
- Viewer: Enter in the find box (and Shift+Enter) and in the password dialog works in the embedded
  viewer. The frame's sandbox stays without `allow-forms`.
- Viewer: an image whose samples are more than 128 MB (16,897 x 3,242 RGB, for example) is drawn, at
  half its resolution; before, its place stayed empty. The notice for a missing image also appears when a
  size limit is the reason.

## 0.8.0 (2026-12-13)

### Added
- `undo()` and `redo()` on the APIs, as the toolbar's buttons; both resolve with
  `{ canUndo, canRedo }`.
- `print()` and `download()` on the APIs, also when the config hides their buttons. `print()`
  rejects with `NOT_ALLOWED` when the document does not allow printing.
- `setTheme(theme)` and `setNightMode(enabled)`: the viewer's colours and night pages after the
  file is open.
- `openSidePanel(panel?)` and `closeSidePanel()`, with `'bookmarks'` or `'thumbnails'`.
- `search(term, { matchCase })`.
- `metaData.password`: the viewer opens an encrypted file with it and does not ask the reader; a
  wrong one rejects with `WRONG_PASSWORD`.
- `enableTextEditing` in the config: the toolbar's Edit text button (full window and light box),
  and the `TEXT_EDITED` event for each edit written, undone or made again (the page number, never
  the text).
- `annotationTools` in the config: the tools the annotation toolbar shows.
- Headless engine: `textItems(index)` (the lines of a page with their boxes and direction),
  `searchPage(index, term, options)` and `search(term, options)` (the matches with their boxes and
  the text around them; `matchCase`, `wholeWord`, `onProgress`, `signal`).
- Headless engine: a URL above 1 MB on a server that answers range requests is read by ranges
  (the end of the file, then each page's objects as it is drawn); `rangeRequests: false` reads it
  whole. For a file read by ranges, `pages` is replaced as pages not read yet get their own size.
- Viewer: these methods, the password in the open message, the two config keys and the event
  (protocol 1, additive); the render worker's text and search operations, and its ranged open.

## 0.7.0 (2026-12-12)

### Added
- `getFormAPIs()` on the APIs: `getFields()`, `setFieldValues(values)` (all or none, each value
  checked as the reader's), `resetForm(names?)`, `exportFormData('xfdf' | 'fdf' | 'json')` and
  `importFormData(data)` (XFDF, FDF or JSON; what the form lacks or refuses is skipped and listed).
- The `FORM_FIELD_VALUE_CHANGED` event: the reader changed a field.
- Viewer: the form methods and the event (protocol 1, additive), and form data bytes beside an
  `importFormData` call.

## 0.6.0 (2026-12-12)

### Added
- `getPageZoom(pageNumber)`, `enableTextSelection(enabled)` and `clearPageSelection(pageNumber)`
  on the APIs. Turning text selection off also hides the text markup tools, as in Adobe's API.
- `getBookmarkAPIs()`: `getBookmarks()` lists the outline with ids, `openBookmark(id)` goes to an
  entry.
- `getAttachmentAPIs()`: `getAttachments()` lists the embedded files and file attachment
  annotations, `getAttachmentBuffer(name)` reads one as `{ buffer: Int8Array }`.
- Events: `PDF_VIEWER_OPEN`, `PDF_VIEWER_READY`, `APP_RENDERING_START`, `PDF_VIEWER_CLOSE`,
  `HYPERLINK_OPEN` and `BOOKMARK_ITEM_CLICK`.
- File preview events, for a callback registered with `enableFilePreviewEvents: true`:
  `PREVIEW_PAGE_CLICK`, `PAGES_IN_VIEW_CHANGE` and `CURRENT_ACTIVE_PAGE`.
- Annotation manager events: `ANNOTATION_MODE_STARTED`, `ANNOTATION_MODE_ENDED` and
  `ANNOTATION_COUNT`.
- Callbacks: `GET_USER_PROFILE_API` (the reader's name becomes the author of their annotations;
  only the name reaches the viewer) and `STATUS_API` (polls your page while a file is open;
  `ApiResponseCode.FILE_MODIFIED` shows a banner naming who changed the file).
- Annotation manager: `removeAnnotationsFromPDF()`, `startAnnotationMode(mode, { defaultColor })`
  and `endAnnotationMode()`.
- Config: `showDisabledSaveButton`, and the `CONTINUOUS` and `SINGLE_PAGE` view modes (fit width
  and fit page). `showToolsOnTextSelection` is accepted and ignored.
- Viewer: the methods and events above (protocol 1, additive), reading attachments in the web
  viewer, the outline panel reporting which entry was chosen, the author name sent with a file,
  and the file-changed banner.

### Changed
- Types: `AnnotationEvent` is a union narrowed by `type`. Code that reads `event.data.id`
  without checking the type first no longer compiles; check `event.type` first.
- Viewer: with a `SAVE_API` callback, the Save button shows once there are changes to save, as
  in Adobe's viewer; before, it was always shown. `showDisabledSaveButton: true` shows it
  disabled until then.
- A new annotation manager hears one `ANNOTATION_COUNT` event. Its own calls still fire no
  events.
- Docs and types: `gotoLocation` no longer claims Adobe counts from the bottom-left (Adobe does
  not document its origin). Behaviour is unchanged.

## 0.5.0 (2026-12-11)

### Added
- TypeScript types for the whole `View` API (`index.d.ts`, and `script.d.ts` for the global
  `PdfViewer` of the script tag): the configuration, callbacks, events, APIs and annotation JSON.
- `addCustomStamp({ data, pageNumber, ... })` on the annotation manager: a PNG, JPEG or PDF page as
  a stamp.
- `getAnnotations({ includeCustomStampData: true })`: custom stamps carry what they draw.
- `fontBaseUrl` in the `View` options: fonts from another folder of the viewer's origin.
- `pdfviewer-embed/engine`: the headless engine, which draws pages into your own canvases, with
  types.
- Viewer: lines, polygons, polylines, callouts and stamps in the annotation JSON. Also fill, dash
  and line endings for shapes, and review statuses on replies (`status`).
- The SDK and the viewer are tested together in Chromium on every change. A protocol test keeps
  every message, method, event and error code of protocol 1 in the viewer (see
  [compatibility](https://ramanacr.github.io/pdf-viewer/sdk/#versions-and-compatibility)).

### Changed
- Viewer: `importXfdf` skips an annotation that is not valid (and its replies) and adds the
  others. Before, one such annotation rejected the whole import.
- Viewer: review statuses in a file are read and come with their `status` object.

### Fixed
- Viewer: a `search()` made right after `previewFile` resolved could end by itself. The viewer
  ran the search again once the document's text was ready, and its `next()` then rejected with
  `SEARCH_ENDED`.
- Viewer: a `gotoLocation()` made right after `previewFile` resolved could be undone by the
  viewer's first scroll to page 1.

## 0.4.1 (2026-10-27)

### Fixed
- The npm release workflow publishes the package tarball by its local path. No change to the
  code.

## 0.4.0 (2026-10-27)

First release on npm. An API like the Adobe PDF Embed API:
- `new View({ divId, baseUrl, isolation, renderInWorker })` and `previewFile` in the four embed
  modes (`SIZED_CONTAINER`, `FULL_WINDOW`, `IN_LINE`, `LIGHT_BOX`);
- files from bytes, a promise or a URL, with range requests (`linearizationInfo`);
- events, the viewer APIs, search and zoom;
- the annotation manager with JSON and XFDF;
- `SAVE_API`;
- forms;
- error codes.
