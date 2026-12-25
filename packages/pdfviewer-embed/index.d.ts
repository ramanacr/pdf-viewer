// Types of the PDF Viewer embed SDK (pdfviewer-embed): the View API, modelled on the Adobe PDF
// Embed API. The reference is https://ramanacr.github.io/pdf-viewer/sdk/; these types follow it.
// The headless engine has its own types: pdfviewer-embed/engine.

// ---------------------------------------------------------------------------------------------
// Enums (PdfViewer.View.Enum)
// ---------------------------------------------------------------------------------------------

export type EmbedMode = 'FULL_WINDOW' | 'SIZED_CONTAINER' | 'IN_LINE' | 'LIGHT_BOX';
/** CONTINUOUS (Adobe's mobile mode) is FIT_WIDTH here; SINGLE_PAGE is FIT_PAGE. */
export type ViewMode = 'FIT_PAGE' | 'FIT_WIDTH' | 'TWO_COLUMN' | 'TWO_COLUMN_FIT_PAGE' | 'CONTINUOUS' | 'SINGLE_PAGE';
export type CallbackType = 'EVENT_LISTENER' | 'SAVE_API' | 'GET_USER_PROFILE_API' | 'STATUS_API';
/** FILE_MODIFIED is STATUS_API's answer when someone else changed the file. */
export type ApiResponseCode = 'SUCCESS' | 'FAIL' | 'FILE_MODIFIED';

export type ErrorCode =
    | 'INVALID_ARGUMENT'
    | 'FILE_NOT_FOUND'
    | 'HTTP_ERROR'
    | 'NETWORK_ERROR'
    | 'NOT_A_PDF'
    | 'TOO_LARGE'
    | 'PASSWORD_REQUIRED'
    | 'WRONG_PASSWORD'
    | 'CERTIFICATE_REQUIRED'
    | 'ENCRYPTION_NOT_SUPPORTED'
    | 'VIEWER_LOAD_FAILED'
    | 'NO_DOCUMENT'
    | 'NOT_ENABLED'
    | 'SEARCH_ENDED'
    | 'NOT_ALLOWED'
    | 'CLOSED'
    | 'VIEWER_ERROR';

/** The events of registerCallback(EVENT_LISTENER, …). */
export type EventType =
    | 'DOCUMENT_OPEN'
    | 'PAGE_VIEW'
    | 'TEXT_COPY'
    | 'TEXT_SEARCH'
    | 'ZOOM_CHANGE'
    | 'DOCUMENT_DOWNLOAD'
    | 'DOCUMENT_PRINT'
    | 'PREVIEW_ERROR'
    | 'APP_RENDERING_START'
    | 'APP_RENDERING_DONE'
    | 'PDF_VIEWER_OPEN'
    | 'PDF_VIEWER_READY'
    | 'PDF_VIEWER_CLOSE'
    | 'HYPERLINK_OPEN'
    | 'BOOKMARK_ITEM_CLICK'
    | 'PAGE_CONTENT_MISSING'
    | 'FORM_FIELD_VALUE_CHANGED'
    | 'TEXT_EDITED'
    // The file preview events (FilePreviewEventType), written out for the enum check.
    | 'PREVIEW_PAGE_CLICK'
    | 'PAGES_IN_VIEW_CHANGE'
    | 'CURRENT_ACTIVE_PAGE';

/** Heard only by a listener registered with `enableFilePreviewEvents: true`. */
export type FilePreviewEventType =
    | 'PREVIEW_PAGE_CLICK'
    | 'PAGES_IN_VIEW_CHANGE'
    | 'CURRENT_ACTIVE_PAGE';

/** The events of the annotation manager's registerEventListener. */
export type AnnotationEventType =
    | 'ANNOTATION_ADDED'
    | 'ANNOTATION_UPDATED'
    | 'ANNOTATION_DELETED'
    | 'ANNOTATION_SELECTED'
    | 'ANNOTATION_UNSELECTED'
    | 'ANNOTATION_CLICKED'
    | 'ANNOTATION_MODE_STARTED'
    | 'ANNOTATION_MODE_ENDED'
    | 'ANNOTATION_COUNT';

type EnumOf<T extends string> = { readonly [K in T]: K };

export interface ViewEnums {
    readonly CallbackType: EnumOf<CallbackType>;
    readonly Events: EnumOf<EventType>;
    readonly AnnotationEvents: EnumOf<AnnotationEventType>;
    readonly ApiResponseCode: EnumOf<ApiResponseCode>;
    readonly EmbedMode: EnumOf<EmbedMode>;
    readonly ViewMode: EnumOf<ViewMode>;
    readonly ErrorCode: EnumOf<ErrorCode>;
}

// ---------------------------------------------------------------------------------------------
// Errors
// ---------------------------------------------------------------------------------------------

/** Every failure of the SDK. `code` says why. */
export declare class PdfViewerError extends Error {
    constructor(code: ErrorCode, message: string, detail?: unknown);
    readonly name: 'PdfViewerError';
    readonly code: ErrorCode;
    /** Extra facts, such as `{ status }` for HTTP_ERROR. */
    readonly detail?: unknown;
    /** For a failed `previewFile`: how far it came. */
    readonly trace?: OpenTrace;
}

/** How far a `previewFile` came: names and numbers only, never the file's name, URL or content. */
export interface OpenTrace {
    /** The steps done, in order, each with the milliseconds since `previewFile` was called. */
    readonly steps: ReadonlyArray<{ readonly step: 'file-ready' | 'viewer-ready' | 'sent-to-viewer' | 'opened'; readonly ms: number }>;
    readonly totalMs: number;
    /** The longest time this page's thread could not run meanwhile. */
    readonly longestStallMs: number;
    /** The page was hidden for part of the time: browsers slow the timers of hidden pages. */
    readonly pageHidden: boolean;
}

// ---------------------------------------------------------------------------------------------
// new View(options)
// ---------------------------------------------------------------------------------------------

export interface ViewOptions {
    /** The id of the element that holds the viewer. */
    divId: string;
    /** The language of the viewer's text: 'en', 'de', 'es', 'fr', 'ja' or 'pt', with or without a region ('de-AT'); English for any other. Default 'en-US'. */
    locale?: string;
    /** Where the viewer files are. Default: the folder of the SDK script (from npm: the project's site). */
    baseUrl?: string | URL;
    /** A folder of the viewer's bundled fonts on the viewer's own origin. Default: fonts/ next to the viewer. */
    fontBaseUrl?: string | URL;
    /** What to do when the viewer has this page's origin: one console warning, or refuse. Default 'warn'. */
    isolation?: 'warn' | 'require';
    /**
     * Draw pages in a Web Worker (preview). Default false. A viewer on this page's origin shares this
     * page's thread: without the worker, a heavy page freezes this page while it is drawn.
     */
    renderInWorker?: boolean;
}

// ---------------------------------------------------------------------------------------------
// previewFile(file, config)
// ---------------------------------------------------------------------------------------------

/** The bytes of a PDF: an ArrayBuffer, a typed array or a Blob. */
export type PdfBytes = ArrayBuffer | ArrayBufferView | Blob;

export interface FileLocation {
    url: string;
    /** Request headers, such as Authorization. */
    headers?: ReadonlyArray<{ key: string; value: string }>;
    /** 'include' sends cookies to another origin. Default: same-origin. */
    credentials?: 'include' | 'same-origin';
    /** false reads the file whole even when the server answers range requests. Default true. */
    rangeRequests?: boolean;
}

/** Adobe-style range reading through your own functions (with content.promise). */
export interface LinearizationInfo {
    getInfo(): Promise<{ fileSize: number }> | { fileSize: number };
    /** The start of the file: the bytes, or { buffer, start }. */
    getInitialBuffer?(): Promise<ArrayBuffer | ArrayBufferView | { buffer: ArrayBuffer | ArrayBufferView; start: number }>;
    /** `end` is inclusive, as in an HTTP Range header. */
    getFileBufferRanges(ranges: Array<{ start: number; end: number }>): Promise<{ bufferList: Array<ArrayBuffer | ArrayBufferView | Blob> } | Array<ArrayBuffer | ArrayBufferView | Blob>>;
}

export type FileContent =
    | { location: FileLocation }
    | { promise: Promise<PdfBytes>; linearizationInfo?: LinearizationInfo }
    | { arrayBuffer: PdfBytes };

export interface FileMetaData {
    /** Shown in the viewer and used for Download and Save. Default 'document.pdf'. */
    fileName?: string;
    /** Comes back in getPDFMetadata() and as target.source of annotations. */
    id?: string;
    /** true removes the annotation tools and form filling. */
    hasReadOnlyAccess?: boolean;
    /**
     * The password of an encrypted file (at most 1024 characters). The viewer opens the file with
     * it and does not ask the reader; when it does not open the file, previewFile rejects with
     * WRONG_PASSWORD.
     */
    password?: string;
}

export interface PreviewFile {
    content: FileContent;
    metaData?: FileMetaData;
}

export interface PreviewConfig {
    embedMode?: EmbedMode;
    defaultViewMode?: ViewMode;
    showDownloadPDF?: boolean;
    showPrintPDF?: boolean;
    showZoomControl?: boolean;
    showBookmarks?: boolean;
    showThumbnails?: boolean;
    showFullScreen?: boolean;
    showAnnotationTools?: boolean;
    /**
     * The tools the annotation toolbar shows (the select button always shows). Default: every
     * tool. 'stamp' also covers custom stamps. startAnnotationMode can still start any tool.
     */
    annotationTools?: StartableAnnotationMode[];
    /**
     * The reader can edit the page text with the toolbar's Edit text button (FULL_WINDOW and
     * LIGHT_BOX). Default false. Each edit fires TEXT_EDITED; SAVE_API and download() get the
     * edited file.
     */
    enableTextEditing?: boolean;
    enableAnnotationAPIs?: boolean;
    includePDFAnnotations?: boolean;
    enableFormFilling?: boolean;
    downloadWithAnnotations?: boolean;
    printWithAnnotations?: boolean;
    focusOnRendering?: boolean;
    /** With SAVE_API: show the Save button, disabled, before there is anything to save. Default false: it shows once there is. */
    showDisabledSaveButton?: boolean;
    exitPDFViewerType?: 'CLOSE' | 'RETURN';
    enableSearchAPIs?: boolean;
    theme?: Theme;
}

// ---------------------------------------------------------------------------------------------
// Events
// ---------------------------------------------------------------------------------------------

export interface EventDataMap {
    DOCUMENT_OPEN: { fileName: string; numPages: number };
    PAGE_VIEW: { pageNumber: number };
    TEXT_COPY: { copiedText: string };
    TEXT_SEARCH: { searchedText: string };
    /** 1 is 100 %. */
    ZOOM_CHANGE: { zoom: number };
    DOCUMENT_DOWNLOAD: { fileName: string };
    DOCUMENT_PRINT: { fileName: string };
    PREVIEW_ERROR: { code: ErrorCode; message: string; trace: OpenTrace };
    APP_RENDERING_START: { fileName: string };
    APP_RENDERING_DONE: { pageNumber: number; ms: number; bytesRead: number; fileSize: number; ranged: boolean };
    /** A page was drawn without some of its content (once per page of a document). Images over a pixel limit count as one. */
    PAGE_CONTENT_MISSING: { pageNumber: number; imagesNotDrawn: number; textNotDrawn: number };
    PDF_VIEWER_OPEN: { fileName: string };
    PDF_VIEWER_READY: Record<string, never>;
    PDF_VIEWER_CLOSE: Record<string, never>;
    /** x and y: the link's top-left corner, in points from the top-left of the page as shown (as gotoLocation takes them). */
    HYPERLINK_OPEN: { type: 'external'; pageNumber: number; x: number; y: number; url: string };
    BOOKMARK_ITEM_CLICK: { title: string; fileName: string };
    /** The reader changed a field and the value was written; value is an array for a list box. */
    FORM_FIELD_VALUE_CHANGED: { name: string; value: string | string[] };
    /**
     * The reader edited the page text (enableTextEditing): an edit written, or one undone or made
     * again. pageNumber is the page of an edit, null for an undo or redo. The text is not sent.
     */
    TEXT_EDITED: { action: 'edit' | 'undo' | 'redo'; pageNumber: number | null };
    PREVIEW_PAGE_CLICK: { pageNumber: number };
    PAGES_IN_VIEW_CHANGE: { startPage: PageInView; endPage: PageInView };
    CURRENT_ACTIVE_PAGE: { pageNumber: number };
}

export interface PageInView {
    pageNumber: number;
    /** The part of the page's height in view, 0 to 1, two decimals. */
    fractionVisible: number;
}

/** An event; narrow it by `type` to get its data. */
export type ViewerEvent = { [K in EventType]: { type: K; data: EventDataMap[K] } }[EventType];

export interface ListenOptions<T extends string> {
    /** The events to hear. Left out or empty: every event. */
    listenOn?: ReadonlyArray<T>;
}

export interface EventListenerOptions extends ListenOptions<EventType> {
    /** Also hear PREVIEW_PAGE_CLICK, PAGES_IN_VIEW_CHANGE and CURRENT_ACTIVE_PAGE. Default false. */
    enableFilePreviewEvents?: boolean;
}

// ---------------------------------------------------------------------------------------------
// Saving (SAVE_API)
// ---------------------------------------------------------------------------------------------

export interface SaveOptions {
    /** Seconds between autosaves when something changed; 0 (default) is never; at most 86400. */
    autoSaveFrequency?: number;
    /** Save when the viewer loses the focus with unsaved changes. Default false. */
    enableFocusPolling?: boolean;
    /** Show the Save button. Default true. */
    showSaveButton?: boolean;
}

export interface SaveMetaData {
    fileName: string;
    id?: string;
}

export type SaveReason = 'button' | 'shortcut' | 'autosave' | 'focus';

export interface SaveResult {
    code: ApiResponseCode;
    /** A new fileName renames the file in the viewer. */
    data?: { metaData?: Partial<SaveMetaData> };
}

/** content is the PDF with the reader's changes, as an incremental update of the file given. */
export type SaveHandler = (metaData: SaveMetaData, content: ArrayBuffer, options: { reason: SaveReason }) => SaveResult | Promise<SaveResult>;

// ---------------------------------------------------------------------------------------------
// The viewer object and its APIs
// ---------------------------------------------------------------------------------------------

export interface PDFMetadata {
    numPages: number;
    pdfTitle: string | null;
    author: string | null;
    subject: string | null;
    keywords: string | null;
    creator: string | null;
    producer: string | null;
    /** "YYYY-MM-DDTHH:mm:ss" as written in the file, or null. */
    creationDate: string | null;
    modDate: string | null;
    pdfVersion: string;
    isEncrypted: boolean;
    isTagged: boolean;
    canCopy: boolean;
    canPrint: boolean;
    wasRepaired: boolean;
    isSigned: boolean;
    /** The certification signature's DocMDP level, or null. */
    certificationLevel: 1 | 2 | 3 | null;
    fileSize: number;
    fileName: string;
    id: string | null;
}

export interface SearchResult {
    /** index counts from 1 over the whole document. */
    currentResult: { pageNumber: number; index: number };
    totalResults: number;
    status: 'IN_PROGRESS' | 'COMPLETED';
}

export interface SearchObject {
    onResultsUpdate(callback: (result: SearchResult) => void): Promise<boolean>;
    next(): Promise<void>;
    previous(): Promise<void>;
    clear(): Promise<void>;
}

export interface ZoomAPIs {
    /** Resolves with the new zoom (1 is 100 %). */
    zoomIn(): Promise<number>;
    zoomOut(): Promise<number>;
    setZoomLevel(level: number): Promise<number>;
    getZoomLimits(): Promise<{ minZoom: number; maxZoom: number }>;
}

/** One entry of the document outline. */
export interface Bookmark {
    /** Its place in the outline, depth first, from 1: what openBookmark takes. */
    id: number;
    title: string;
    /** The page it goes to; null when it goes nowhere in this document. */
    pageNumber: number | null;
    children: Bookmark[];
}

export interface BookmarkAPIs {
    getBookmarks(): Promise<Bookmark[]>;
    /** Resolves false when there is no such bookmark, or it goes nowhere in this document. */
    openBookmark(id: number): Promise<boolean>;
}

/** A file embedded in the document. Name and description are the document's text. */
export interface Attachment {
    name: string;
    description: string | null;
    mimeType: string | null;
    created: Date | null;
    modified: Date | null;
    /** Bytes; null when the data cannot be decoded. */
    size: number | null;
    /** For a file attachment annotation: its page. Null for the document's embedded files list. */
    pageNumber: number | null;
}

export interface AttachmentAPIs {
    getAttachments(): Promise<Attachment[]>;
    /** The first attachment of that name; rejects with INVALID_ARGUMENT when there is none. */
    getAttachmentBuffer(name: string): Promise<{ buffer: Int8Array }>;
}

export type FormFieldType = 'text' | 'checkbox' | 'radio' | 'combobox' | 'listbox';

/** A form field (pushbuttons and signature fields are not listed). Names and texts are the document's. */
export interface FormField {
    /** The full name, as setFieldValues and the form data name it ("person.name"). */
    name: string;
    type: FormFieldType;
    /** A list box's selections; a check box or radio button's state ("Off" when not on); else the text. */
    value: string | string[];
    defaultValue: string;
    readOnly: boolean;
    required: boolean;
    /** The pages of its widgets, from 1. */
    pages: number[];
    /** A combo box or list box: value is what setFieldValues takes, label what the reader sees. */
    options?: { value: string; label: string }[];
    /** A check box or radio button: its "on" states (each radio button has its own). */
    states?: string[];
    multiline?: boolean;
    password?: boolean;
    maxLength?: number;
    multiSelect?: boolean;
    editable?: boolean;
    tooltip?: string;
}

/** Each field's full name to its value: a string, or an array of strings for a list box. */
export type FormValues = Record<string, string | string[]>;

export type FormDataFormat = 'xfdf' | 'fdf' | 'json';

export interface FormAPIs {
    getFields(): Promise<FormField[]>;
    /**
     * Sets fields as the reader would (all or none): an unknown or read-only field, or a value the
     * field does not take, rejects with INVALID_ARGUMENT. Resolves once the values (and the
     * calculations they cause) are written, with the fields that changed.
     */
    setFieldValues(values: FormValues): Promise<{ changed: string[] }>;
    /** Back to the defaults: every field, or those named. */
    resetForm(fieldNames?: string[]): Promise<{ changed: string[] }>;
    /** XFDF (the default) and JSON as a string; FDF as an ArrayBuffer. */
    exportFormData(format?: 'xfdf' | 'json'): Promise<string>;
    exportFormData(format: 'fdf'): Promise<ArrayBuffer>;
    /**
     * XFDF, FDF or JSON (told apart by their start). Fields the form does not have, and values a
     * field does not take, are skipped and listed.
     */
    importFormData(data: string | ArrayBuffer | ArrayBufferView | Blob): Promise<{ changed: string[]; unknownFields: string[]; refusedFields: string[] }>;
}

export interface ViewerAPIs {
    getPDFMetadata(): Promise<PDFMetadata>;
    getCurrentPage(): Promise<number>;
    /** x and y are PDF points from the top-left of the page as shown. */
    gotoLocation(pageNumber: number, x?: number, y?: number): Promise<void>;
    getSelectedContent(): Promise<{ type: 'text'; data: string }>;
    getZoomAPIs(): ZoomAPIs;
    /** The zoom of a page (every page has the same zoom: 1 is 100%). */
    getPageZoom(pageNumber: number): Promise<number>;
    /** false clears the selection and turns off selecting text and the text markup tools. */
    enableTextSelection(enabled: boolean): Promise<void>;
    /** Clears the selection when it is on that page. */
    clearPageSelection(pageNumber: number): Promise<void>;
    getBookmarkAPIs(): BookmarkAPIs;
    getAttachmentAPIs(): AttachmentAPIs;
    getFormAPIs(): FormAPIs;
    /** Needs enableSearchAPIs: true. */
    search(term: string, options?: SearchOptions): Promise<SearchObject>;
    /** Undoes the last change, as the toolbar's Undo does, and says what can be undone and redone after it. */
    undo(): Promise<UndoState>;
    redo(): Promise<UndoState>;
    /**
     * Opens the browser's print dialog, as the Print button does (also when showPrintPDF is
     * false). Rejects with NOT_ALLOWED when the document does not allow printing.
     */
    print(): Promise<void>;
    /** Downloads the PDF, as the Download button does (also when showDownloadPDF is false). */
    download(): Promise<void>;
    /** The viewer's colours, as the theme key of the config. */
    setTheme(theme: Theme): Promise<void>;
    /** Pages drawn light on dark, as the night button does. */
    setNightMode(enabled: boolean): Promise<void>;
    /**
     * Opens the side panel (FULL_WINDOW and LIGHT_BOX), on the panel given or the one it showed
     * last. Rejects with NOT_ENABLED for a panel the config hides.
     */
    openSidePanel(panel?: SidePanel): Promise<void>;
    closeSidePanel(): Promise<void>;
}

export interface SearchOptions {
    /** Only text whose letters have the same case. Default false. */
    matchCase?: boolean;
}

export interface UndoState {
    canUndo: boolean;
    canRedo: boolean;
}

export type SidePanel = 'bookmarks' | 'thumbnails';

export type Theme = 'system' | 'light' | 'dark';

/** What previewFile resolves with: the APIs of one open document. */
export interface Viewer {
    getAPIs(): Promise<ViewerAPIs>;
    /** Needs enableAnnotationAPIs: true. */
    getAnnotationManager(): Promise<AnnotationManager>;
}

// ---------------------------------------------------------------------------------------------
// Annotations
// ---------------------------------------------------------------------------------------------

export type AnnotationSubtype =
    | 'highlight' | 'underline' | 'strikeout'
    | 'note' | 'freetext' | 'ink'
    | 'square' | 'circle' | 'line' | 'polygon' | 'polyline'
    | 'stamp';

/** ISO 32000-2 Table 179. */
export type LineEnding =
    | 'None' | 'Square' | 'Circle' | 'Diamond' | 'OpenArrow' | 'ClosedArrow'
    | 'Butt' | 'ROpenArrow' | 'RClosedArrow' | 'Slash';

export type StandardStampName =
    | 'Approved' | 'SBCompleted' | 'Confidential' | 'Draft' | 'Final' | 'ForComment'
    | 'ForPublicRelease' | 'SBInformationOnly' | 'NotApproved' | 'NotForPublicRelease'
    | 'SBPreliminaryResults' | 'Received' | 'SBReviewed' | 'SBRevised' | 'SBVoid'
    | 'Expired' | 'TopSecret' | 'AsIs' | 'Experimental' | 'Sold' | 'Departmental';

/** PDF points in the page's user space: origin at the lower left, y up. */
export interface AnnotationSelector {
    /** The page, counted from 0. */
    node: { index: number };
    subtype: AnnotationSubtype;
    boundingBox?: [number, number, number, number];
    /** Text markup: 8 numbers per quadrilateral. */
    quadPoints?: number[];
    /** Ink: one array of x, y pairs per stroke. */
    inkList?: number[][];
    /** Line: its two points; polygon and polyline: the vertices. */
    vertices?: number[];
    /** Line and polyline: start and end. */
    lineEndings?: [LineEnding, LineEnding];
    /** Freetext callout: the spot it points to first. */
    callout?: number[];
    calloutEnding?: LineEnding;
    /** Stamp: a standard name, or 'Custom' for a stamp from addCustomStamp. */
    stampName?: StandardStampName | 'Custom';
    /** Stamps: true for a custom stamp (read only). */
    customStamp?: boolean;
    /** With getAnnotations({ includeCustomStampData: true }): the one-page PDF that draws it, base64. */
    customStampData?: { kind: 'image' | 'page'; mimeType: 'application/pdf'; data: string };
    /** #RRGGBB. */
    strokeColor?: string;
    fillColor?: string;
    /** Dash and gap lengths in points; null or [] for a solid line. */
    dashPattern?: number[] | null;
    strokeWidth?: number;
    opacity?: number;
    fontSize?: number;
}

export interface AnnotationCreator {
    type: 'Person';
    name: string;
}

interface AnnotationBase {
    /** 1 to 200 characters; made when missing. */
    id?: string;
    type: 'Annotation';
    bodyValue?: string;
    creator?: AnnotationCreator;
    /** ISO 8601; made when missing. */
    created?: string;
    modified?: string;
}

/** An annotation on a page. */
export interface PageAnnotation extends AnnotationBase {
    motivation?: 'highlighting' | 'commenting';
    target: { source?: string; selector: AnnotationSelector };
}

/** A reply to another annotation, or a review status (a reply with `status`). */
export interface ReplyAnnotation extends AnnotationBase {
    motivation: 'replying';
    /** The id of the annotation it answers. */
    target: string;
    status?: { state: string; stateModel: string };
}

export type Annotation = PageAnnotation | ReplyAnnotation;

/** An annotation as the viewer keeps it: id, author and dates are always there. */
export type StoredAnnotation = Annotation & { id: string; created: string; modified: string };

export interface AnnotationFilter {
    annotationIds?: string[];
    /** Pages from 1. */
    pageRange?: { startPage: number; endPage: number };
}

export interface GetAnnotationsFilter extends AnnotationFilter {
    includeCustomStampData?: boolean;
}

export interface AnnotationManagerConfig {
    showToolbar?: boolean;
    showCommentsPanel?: boolean;
    downloadWithAnnotations?: boolean;
    printWithAnnotations?: boolean;
    /** The author of the reader's new annotations. Default 'Guest'. */
    authorName?: string;
}

export interface CustomStampOptions {
    /** A PNG or JPEG picture, or a PDF. */
    data: PdfBytes;
    /** The page to stamp, from 1. Default 1. */
    pageNumber?: number | null;
    /** The box it is fitted in, keeping its shape. Default: centred, 2 inches across. */
    boundingBox?: [number, number, number, number];
    /** For a PDF: the page to use, from 1. Default 1. */
    sourcePage?: number | null;
}

/** The tool a reader draws or marks with: the names startAnnotationMode takes. */
export type AnnotationMode =
    | 'highlight' | 'underline' | 'strikeout' | 'note' | 'freetext' | 'callout' | 'ink'
    | 'square' | 'circle' | 'line' | 'arrow' | 'polygon' | 'polyline' | 'stamp' | 'customstamp';

/** The modes startAnnotationMode takes: the tools except a custom stamp, and Adobe's 'shape'. */
export type StartableAnnotationMode = Exclude<AnnotationMode, 'customstamp'> | 'shape';

export interface AnnotationModeOptions {
    /** The tool's colour, "#RRGGBB". Other Adobe options (cursor, fontSize, strokeWidth) are accepted and not used yet. */
    defaultColor?: string;
    cursor?: string;
    fontSize?: number;
    strokeWidth?: number;
}

/** An annotation manager event; narrow it by `type` to get its data. */
export type AnnotationEvent =
    | {
        type: 'ANNOTATION_ADDED' | 'ANNOTATION_UPDATED' | 'ANNOTATION_DELETED'
            | 'ANNOTATION_SELECTED' | 'ANNOTATION_UNSELECTED' | 'ANNOTATION_CLICKED';
        data: StoredAnnotation;
    }
    | { type: 'ANNOTATION_MODE_STARTED' | 'ANNOTATION_MODE_ENDED'; data: { mode: AnnotationMode } }
    | { type: 'ANNOTATION_COUNT'; data: { count: number } };

export interface AnnotationManager {
    /** 1 to 1000 annotations, all or none. */
    addAnnotations(list: Annotation[]): Promise<StoredAnnotation[]>;
    getAnnotations(filter?: GetAnnotationsFilter): Promise<StoredAnnotation[]>;
    selectAnnotation(id: string): Promise<StoredAnnotation>;
    unselectAnnotation(): Promise<void>;
    /** Replaces the annotation with the same id. */
    updateAnnotation(annotation: Annotation & { id: string }): Promise<StoredAnnotation>;
    /** {} deletes every annotation. Resolves with the deleted ones, replies too. */
    deleteAnnotations(filter: AnnotationFilter): Promise<StoredAnnotation[]>;
    setConfig(config: AnnotationManagerConfig): Promise<void>;
    addCustomStamp(options: CustomStampOptions): Promise<StoredAnnotation>;
    /** The annotations as an XFDF document. */
    exportXfdf(): Promise<string>;
    /** Removes every annotation, those the file came with too. Fires no events. */
    removeAnnotationsFromPDF(): Promise<void>;
    /** Picks the tool for the reader, as the toolbar does ('shape' is the rectangle). Fires ANNOTATION_MODE_STARTED. */
    startAnnotationMode(mode: StartableAnnotationMode, options?: AnnotationModeOptions): Promise<void>;
    /** Back to the select tool. Fires ANNOTATION_MODE_ENDED when a tool was on. */
    endAnnotationMode(): Promise<void>;
    /** Resolves with the annotations added. */
    importXfdf(xml: string): Promise<StoredAnnotation[]>;
    registerEventListener(handler: (event: AnnotationEvent) => void, options?: ListenOptions<AnnotationEventType>): void;
}

// ---------------------------------------------------------------------------------------------
// User profile and file status
// ---------------------------------------------------------------------------------------------

export interface UserProfileResult {
    code: 'SUCCESS' | 'FAIL';
    data?: { userProfile: { name?: string; firstName?: string; lastName?: string; email?: string } };
}

export interface StatusResult {
    code: 'SUCCESS' | 'FAIL' | 'FILE_MODIFIED';
    data?: { modifiedBy?: { name?: string; email?: string } };
}

export interface StatusOptions {
    /** Seconds between asks, 1 to 86400. Default 10. */
    filePollFrequency?: number;
    /** Keep asking after FILE_MODIFIED. Default false. */
    keepPolling?: boolean;
}

// ---------------------------------------------------------------------------------------------
// View
// ---------------------------------------------------------------------------------------------

/** One viewer in one element of the page. */
export declare class View {
    static readonly Enum: ViewEnums;

    constructor(options: ViewOptions);

    registerCallback(type: 'EVENT_LISTENER', handler: (event: ViewerEvent) => void, options?: EventListenerOptions): void;
    registerCallback(type: 'SAVE_API', handler: SaveHandler, options?: SaveOptions): void;
    /** The reader's name becomes the author of the annotations they make in the next file opened. */
    registerCallback(type: 'GET_USER_PROFILE_API', handler: () => Promise<UserProfileResult> | UserProfileResult): void;
    /** Asked every filePollFrequency seconds while a file is open; FILE_MODIFIED tells the reader. */
    registerCallback(type: 'STATUS_API', handler: (metaData: SaveMetaData) => Promise<StatusResult> | StatusResult, options?: StatusOptions): void;

    /** Resolves when the document is open; rejects with a PdfViewerError. */
    previewFile(file: PreviewFile, config?: PreviewConfig): Promise<Viewer>;

    /** Removes the viewer from the page. The View can show a file again afterwards. */
    destroy(): void;
}

/** The SDK's version, as in package.json. */
export declare const version: string;

export interface PdfViewerNamespace {
    readonly View: typeof View;
    readonly PdfViewerError: typeof PdfViewerError;
    readonly version: string;
    readonly protocolVersion: number;
}

declare const PdfViewer: PdfViewerNamespace;
export default PdfViewer;
