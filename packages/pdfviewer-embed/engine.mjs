// PDF Viewer headless engine from npm: draws PDF pages into your own canvases, with no iframe
// and no viewer UI (https://ramanacr.github.io/pdf-viewer/sdk/#headless-engine).
//
//   import { createEngine } from 'pdfviewer-embed/engine';
//   const doc = await createEngine().open(url);
//
// A bundler moves this file, so its own URL does not say where the engine files are. They are
// not in the package: by default they come from the project's site (the same files as the
// viewer). Pass baseUrl to createEngine to use a copy you host. Importing this module touches no
// browser global, so it is safe in server-side rendering.
import { createEngine as create, ErrorCode, PdfEngineError, version } from './pdfviewer-engine.mjs';

const DEFAULT_BASE_URL = 'https://ramanacr.github.io/pdf-viewer/demo/';

/** A headless engine; options as in pdfviewer-engine.mjs (baseUrl defaults to the project's site). */
export function createEngine(options = {}) {
    if (options === null || typeof options !== 'object') return create(options);
    return create({ ...options, baseUrl: options.baseUrl ?? DEFAULT_BASE_URL });
}

export { ErrorCode, PdfEngineError, version };
