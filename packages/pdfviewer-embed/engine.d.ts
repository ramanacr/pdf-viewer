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
}

export interface PdfEngineDocument {
    readonly pageCount: number;
    readonly pages: readonly PdfEnginePage[];
    /** Page `index` (0-based) as shown, in points. */
    pageSize(index: number): { width: number; height: number };
    /** Draws page `index` (0-based) into `canvas` at `scale` pixels per point; the canvas is resized to the page. */
    renderPage(index: number, canvas: HTMLCanvasElement | OffscreenCanvas, scale: number,
        options?: { signal?: AbortSignal }): Promise<PdfEngineRenderResult>;
    /** The plain text of page `index` (0-based), in reading order. */
    textContent(index: number, options?: { signal?: AbortSignal }): Promise<string>;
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
