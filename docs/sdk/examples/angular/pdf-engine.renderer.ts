// The PDF Viewer headless engine as the page renderer of an Angular document viewer control that
// draws its own UI and asks the app for a renderer through an injection token (here
// STAR_DOCUMENT_RENDERER, as in @star-ng/ui's star-document-viewer). Copy into your app: this file
// is not run here.
//
//   npm install pdfviewer-embed
//
// app.config.ts:
//   providers: [{ provide: STAR_DOCUMENT_RENDERER, useFactory: () => new PdfEngineRenderer() }]
//
// The engine files (the WebAssembly runtime and the fonts) come from the project's site by
// default; for production pass baseUrl and host a pinned copy (docs/sdk, "Headless engine").

import { createEngine, type PdfEngine, type PdfEngineDocument } from 'pdfviewer-embed/engine';

// The renderer interface the control asks for (from the control's package in a real app).
interface StarDocumentRenderer {
    load(source: string | ArrayBuffer | Blob, options?: { signal?: AbortSignal }):
        Promise<{ pageCount: number; pageSize(index: number): { width: number; height: number } }>;
    renderPage(index: number, canvas: HTMLCanvasElement, scale: number, options?: { signal?: AbortSignal }): Promise<void>;
    textContent?(index: number): Promise<string>;
    dispose(): void;
}

export class PdfEngineRenderer implements StarDocumentRenderer {
    // Created on the first load, so that server-side rendering never starts a worker.
    private engine: PdfEngine | null = null;
    private doc: PdfEngineDocument | null = null;

    constructor(private readonly options: { baseUrl?: string; fontBaseUrl?: string } = {}) {}

    async load(source: string | ArrayBuffer | Blob, options?: { signal?: AbortSignal }) {
        this.doc?.dispose();
        this.doc = null;
        this.engine ??= createEngine(this.options);
        const doc = await this.engine.open(source, { signal: options?.signal });
        this.doc = doc;
        return { pageCount: doc.pageCount, pageSize: (index: number) => doc.pageSize(index) };
    }

    async renderPage(index: number, canvas: HTMLCanvasElement, scale: number, options?: { signal?: AbortSignal }) {
        if (!this.doc) throw new Error('No document is loaded.');
        // scale is pixels per PDF point; the control already multiplies by devicePixelRatio.
        await this.doc.renderPage(index, canvas, scale, { signal: options?.signal });
    }

    textContent(index: number) {
        if (!this.doc) return Promise.reject(new Error('No document is loaded.'));
        return this.doc.textContent(index);
    }

    dispose() {
        this.doc?.dispose();
        this.doc = null;
        this.engine?.dispose();
        this.engine = null;
    }
}
