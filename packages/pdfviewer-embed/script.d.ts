// Types of pdfviewer-embed/script: the SDK as a classic script that defines the global PdfViewer.
// The types are those of the module entry (pdfviewer-embed).
import type { PdfViewerNamespace } from './index.js';

declare global {
    var PdfViewer: PdfViewerNamespace;
}

export {};
