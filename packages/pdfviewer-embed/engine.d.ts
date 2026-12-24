// Types of the PDF Viewer headless engine (pdfviewer-embed/engine).

export declare const ErrorCode: Readonly<{
    INVALID_ARGUMENT: 'INVALID_ARGUMENT';
    FILE_NOT_FOUND: 'FILE_NOT_FOUND';
    HTTP_ERROR: 'HTTP_ERROR';
    NETWORK_ERROR: 'NETWORK_ERROR';
    NOT_A_PDF: 'NOT_A_PDF';
    TOO_LARGE: 'TOO_LARGE';
    PASSWORD_REQUIRED: 'PASSWORD_REQUIRED';
    WRONG_PASSWORD: 'WRONG_PASSWORD';
    CERTIFICATE_REQUIRED: 'CERTIFICATE_REQUIRED';
    ENCRYPTION_NOT_SUPPORTED: 'ENCRYPTION_NOT_SUPPORTED';
    VIEWER_LOAD_FAILED: 'VIEWER_LOAD_FAILED';
    CLOSED: 'CLOSED';
    VIEWER_ERROR: 'VIEWER_ERROR';
}>;
export type PdfEngineErrorCode = (typeof ErrorCode)[keyof typeof ErrorCode];

/** Every failure of the engine except a cancelled call (a DOMException named AbortError). */
export declare class PdfEngineError extends Error {
    readonly code: PdfEngineErrorCode;
}

export interface PdfEngineOptions {
    /** The folder of the engine files (js/, _framework/, fonts/). Default: the project's site. */
    baseUrl?: string | URL;
    /** A folder of the bundled fonts on the same origin as baseUrl. Default: baseUrl + 'fonts/'. */
    fontBaseUrl?: string | URL;
}

export interface PdfEngineOpenOptions {
    signal?: AbortSignal;
    /** For an encrypted document. */
    password?: string;
    /** For a URL source: request headers, such as Authorization. */
    headers?: Record<string, string>;
    /** For a URL source: send cookies to another origin. */
    withCredentials?: boolean;
    /**
     * For an http(s) URL source: read a file above 1 MB by ranges when the server answers range
     * requests (and, from another origin, exposes Content-Range). Default true; false reads it whole.
     */
    rangeRequests?: boolean;
}

export interface PdfEnginePage {
    /** The page's width as shown, in PDF points (1/72 inch), its /Rotate applied. */
    readonly width: number;
    /** The page's height as shown, in PDF points, its /Rotate applied. */
    readonly height: number;
    /** The page's /Rotate, in degrees: 0, 90, 180 or 270. */
    readonly rotation: number;
}

export interface PdfEngineRenderResult {
    /** The canvas's new width and height, in pixels. */
    width: number;
    height: number;
    /** The scale used: lower than asked for a page larger than 4096 x 4096 pixels. */
    scale: number;
    /** Images missing from the canvas (damaged, over a size limit, an unknown format); 0 when the page is complete. Those over a pixel limit count as one. */
    imagesNotDrawn: number;
    /** Text runs missing because no font for them could be loaded. */
    textNotDrawn: number;
}

/** A line of text and its box, in points from the top-left of the page as shown. */
export interface PdfEngineTextItem {
    text: string;
    x: number;
    y: number;
    width: number;
    height: number;
    /** The direction of the text in degrees, clockwise on the page as shown: 0 left to right, 90 top to bottom. */
    angle: number;
}

export interface PdfEngineRect {
    x: number;
    y: number;
    width: number;
    height: number;
}

export interface PdfEngineSearchHit {
    /** The page of the match (0-based). */
    pageIndex: number;
    /** The boxes of the match (more than one when it runs over lines), in points from the top-left of the page as shown. */
    rects: PdfEngineRect[];
    /** Text before and after the match on its page, for a results list; line breaks as spaces. */
    before: string;
    match: string;
    after: string;
}

export interface PdfEngineSearchOptions {
    /** Only text with the same capital and small letters. Default false. */
    matchCase?: boolean;
    /** Only whole words. Default false. */
    wholeWord?: boolean;
    signal?: AbortSignal;
}

export interface PdfEngineDocument {
    readonly pageCount: number;
    /**
     * Each page's size. For a file read by ranges, a page not read yet has the first page's size
     * until it is drawn or its text is read; this array is then replaced.
     */
    readonly pages: readonly PdfEnginePage[];
    /** Page `index` (0-based) as shown, in points. */
    pageSize(index: number): { width: number; height: number };
    /** Draws page `index` (0-based) into `canvas` at `scale` pixels per point; the canvas is resized to the page. */
    renderPage(index: number, canvas: HTMLCanvasElement | OffscreenCanvas, scale: number,
        options?: { signal?: AbortSignal }): Promise<PdfEngineRenderResult>;
    /** The plain text of page `index` (0-based), in reading order. */
    textContent(index: number, options?: { signal?: AbortSignal }): Promise<string>;
    /** The lines of text of page `index` (0-based), in reading order, with their boxes. */
    textItems(index: number, options?: { signal?: AbortSignal }): Promise<PdfEngineTextItem[]>;
    /** The matches of `term` on page `index` (0-based). */
    searchPage(index: number, term: string, options?: PdfEngineSearchOptions): Promise<PdfEngineSearchHit[]>;
    /** Every match of `term`, page by page; onProgress is called after each page. */
    search(term: string, options?: PdfEngineSearchOptions & { onProgress?: (pagesSearched: number, pageCount: number) => void }): Promise<PdfEngineSearchHit[]>;
    /** Closes the document and frees its memory. */
    dispose(): void;
}

export interface PdfEngine {
    /** Opens a document from a URL, an ArrayBuffer, a typed array or a Blob. */
    open(source: string | URL | ArrayBuffer | ArrayBufferView | Blob, options?: PdfEngineOpenOptions): Promise<PdfEngineDocument>;
    /** Closes every document and stops the engine's worker. */
    dispose(): void;
}

/** A headless engine: one Web Worker, started at the first open. */
export declare function createEngine(options?: PdfEngineOptions): PdfEngine;

/** The engine's version (the embed SDK's version). */
export declare const version: string;
