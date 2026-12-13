// Compile-time checks of the SDK's types (packages/pdfviewer-embed/*.d.ts): typical code from the
// docs must compile, and misuse must not. Run by the npm workflow with tsc; nothing here runs.
import PdfViewer, { View, PdfViewerError, version } from 'pdfviewer-embed';
import type { Annotation, PreviewConfig, ViewerEvent, StoredAnnotation, AnnotationMode } from 'pdfviewer-embed';
import { createEngine } from 'pdfviewer-embed/engine';
import 'pdfviewer-embed/script';

export async function docsExamples(): Promise<void> {
    const view = new View({ divId: 'viewer', baseUrl: 'https://pdf.example.com/', isolation: 'require' });
    const v: string = version;
    const same: typeof View = PdfViewer.View;
    const fromScript: typeof View = globalThis.PdfViewer.View;
    void v; void same; void fromScript;

    view.registerCallback(View.Enum.CallbackType.EVENT_LISTENER, (event: ViewerEvent) => {
        if (event.type === 'PAGE_VIEW') {
            const page: number = event.data.pageNumber;
            void page;
        } else if (event.type === 'APP_RENDERING_DONE') {
            const ranged: boolean = event.data.ranged;
            void ranged;
        }
    }, { listenOn: ['PAGE_VIEW', 'APP_RENDERING_DONE'] });
    view.registerCallback('EVENT_LISTENER', event => {
        if (event.type === 'PAGES_IN_VIEW_CHANGE') {
            const shown: number = event.data.startPage.fractionVisible + event.data.endPage.pageNumber;
            void shown;
        } else if (event.type === 'HYPERLINK_OPEN') {
            const url: string = event.data.url;
            void url;
        } else if (event.type === 'BOOKMARK_ITEM_CLICK') {
            const title: string = event.data.title;
            void title;
        }
    }, { enableFilePreviewEvents: true, listenOn: ['PAGES_IN_VIEW_CHANGE', 'PREVIEW_PAGE_CLICK', 'HYPERLINK_OPEN', 'BOOKMARK_ITEM_CLICK', 'PDF_VIEWER_READY'] });

    view.registerCallback('SAVE_API', async (metaData, content, options) => {
        const bytes: number = content.byteLength;
        const why: 'button' | 'shortcut' | 'autosave' | 'focus' = options.reason;
        void bytes; void why;
        return { code: View.Enum.ApiResponseCode.SUCCESS, data: { metaData } };
    }, { autoSaveFrequency: 30, enableFocusPolling: true });

    const config: PreviewConfig = { embedMode: 'SIZED_CONTAINER', enableAnnotationAPIs: true, enableSearchAPIs: true, theme: 'dark' };
    const viewer = await view.previewFile(
        { content: { location: { url: '/files/report.pdf', headers: [{ key: 'Authorization', value: 'Bearer x' }] } }, metaData: { fileName: 'report.pdf', id: 'r1' } },
        config);
    await view.previewFile({ content: { arrayBuffer: new Uint8Array(8) } });
    await view.previewFile({ content: { promise: fetch('/a.pdf').then(r => r.blob()) } });

    const apis = await viewer.getAPIs();
    const meta = await apis.getPDFMetadata();
    const pageZoom: number = await apis.getPageZoom(1);
    await apis.enableTextSelection(false);
    await apis.clearPageSelection(1);
    const [first] = await apis.getBookmarkAPIs().getBookmarks();
    const opened: boolean = first ? await apis.getBookmarkAPIs().openBookmark(first.id) : false;
    const childTitles: string[] = first ? first.children.map(c => c.title) : [];
    const files = await apis.getAttachmentAPIs().getAttachments();
    const modified: Date | null = files[0]?.modified ?? null;
    const { buffer } = await apis.getAttachmentAPIs().getAttachmentBuffer('data.csv');
    const firstByte: number | undefined = buffer[0];
    void pageZoom; void opened; void childTitles; void modified; void firstByte;
    const forms = apis.getFormAPIs();
    const fields = await forms.getFields();
    const choices: string[] = fields.find(f => f.type === 'listbox')?.options?.map(o => o.value) ?? [];
    const { changed } = await forms.setFieldValues({ 'person.name': 'Ada', fruit: ['Apple', 'Cherry'], agree: 'Yes' });
    await forms.resetForm(['person.name']);
    const formXfdf: string = await forms.exportFormData();
    const json: string = await forms.exportFormData('json');
    const fdf: ArrayBuffer = await forms.exportFormData('fdf');
    const report = await forms.importFormData(fdf);
    const skipped: string[] = [...report.unknownFields, ...report.refusedFields];
    await forms.importFormData(new Blob([json]));
    void choices; void changed; void formXfdf; void skipped;
    const pages: number = meta.numPages;
    const level: 1 | 2 | 3 | null = meta.certificationLevel;
    void pages; void level;
    await apis.gotoLocation(2, 0, 100);
    const zoom: number = await apis.getZoomAPIs().setZoomLevel(1.5);
    void zoom;
    const search = await apis.search('total');
    await search.onResultsUpdate(r => { const n: number = r.totalResults; void n; });
    await search.next();
    await apis.search('Total', { matchCase: true });
    const state: boolean = (await apis.undo()).canRedo && (await apis.redo()).canUndo;
    void state;
    await apis.print();
    await apis.download();
    await apis.setTheme('dark');
    await apis.setNightMode(true);
    await apis.openSidePanel('thumbnails');
    await apis.openSidePanel();
    await apis.closeSidePanel();
    await view.previewFile({ content: { arrayBuffer: new ArrayBuffer(1) }, metaData: { fileName: 'locked.pdf', password: 'secret' } });
    await view.previewFile({ content: { arrayBuffer: new ArrayBuffer(1) } }, { enableTextEditing: true, annotationTools: ['highlight', 'note', 'shape'] });
    view.registerCallback('EVENT_LISTENER', (event: ViewerEvent) => {
        if (event.type === 'TEXT_EDITED') { const page: number | null = event.data.pageNumber; const a: 'edit' | 'undo' | 'redo' = event.data.action; void page; void a; }
    });

    const manager = await viewer.getAnnotationManager();
    const highlight: Annotation = {
        type: 'Annotation', motivation: 'highlighting', bodyValue: 'Check',
        target: { selector: { node: { index: 0 }, subtype: 'highlight', quadPoints: [0, 10, 10, 10, 0, 0, 10, 0], strokeColor: '#FFD400' } },
    };
    const added: StoredAnnotation[] = await manager.addAnnotations([highlight]);
    await manager.addAnnotations([{ type: 'Annotation', motivation: 'replying', bodyValue: 'Agreed.', target: added[0].id }]);
    await manager.updateAnnotation({ ...added[0], bodyValue: 'Checked' });
    await manager.deleteAnnotations({ pageRange: { startPage: 1, endPage: 2 } });
    await manager.setConfig({ authorName: 'Ada', showCommentsPanel: true });
    await manager.addCustomStamp({ data: new Blob([]), pageNumber: 1, boundingBox: [72, 72, 216, 144] });
    const xfdf: string = await manager.exportXfdf();
    await manager.importXfdf(xfdf);
    manager.registerEventListener(e => {
        if (e.type === 'ANNOTATION_ADDED') { const id: string = e.data.id; void id; }
        else if (e.type === 'ANNOTATION_MODE_STARTED') { const mode: AnnotationMode = e.data.mode; void mode; }
        else if (e.type === 'ANNOTATION_COUNT') { const count: number = e.data.count; void count; }
    }, { listenOn: ['ANNOTATION_ADDED', 'ANNOTATION_MODE_STARTED', 'ANNOTATION_COUNT'] });
    await manager.startAnnotationMode('highlight', { defaultColor: '#FFCC00' });
    await manager.startAnnotationMode('shape');
    await manager.endAnnotationMode();
    await manager.removeAnnotationsFromPDF();
    view.registerCallback('GET_USER_PROFILE_API', async () => ({
        code: View.Enum.ApiResponseCode.SUCCESS, data: { userProfile: { name: 'Ada Lovelace', email: 'ada@example.com' } },
    }));
    view.registerCallback('STATUS_API', async (metaData) => ({ code: 'FILE_MODIFIED', data: { modifiedBy: { name: 'Grace' } } }),
        { filePollFrequency: 30, keepPolling: true });
    view.registerCallback('STATUS_API', (metaData) => ({ code: metaData.fileName ? 'SUCCESS' as const : 'FAIL' as const }));
    await view.previewFile({ content: { arrayBuffer: new ArrayBuffer(1) } }, { defaultViewMode: 'SINGLE_PAGE', showDisabledSaveButton: true });

    try {
        await view.previewFile({ content: { location: { url: '/missing.pdf' } } });
    } catch (e) {
        if (e instanceof PdfViewerError && e.code === View.Enum.ErrorCode.FILE_NOT_FOUND) view.destroy();
    }

    const doc = await createEngine().open('/files/report.pdf', { rangeRequests: false });
    void doc.pageCount;
    const lines = await doc.textItems(0);
    const firstLine: { x: number; angle: number } = lines[0]; void firstLine;
    const hits = await doc.search('total', { matchCase: true, onProgress: (done, of) => void (done / of) });
    const box: number = hits[0].rects[0].width + hits[0].pageIndex; void box;
    await doc.searchPage(0, 'total', { wholeWord: true });
}

export async function misuseApis(viewer: Awaited<ReturnType<View['previewFile']>>): Promise<void> {
    const apis = await viewer.getAPIs();
    // @ts-expect-error form values are strings or arrays of strings, not booleans
    void apis.getFormAPIs().setFieldValues({ agree: true });
    // @ts-expect-error FDF is not given back as a string
    const notText: string = await apis.getFormAPIs().exportFormData('fdf'); void notText;
    // @ts-expect-error the side panels are 'bookmarks' and 'thumbnails'
    void apis.openSidePanel('comments');
    // @ts-expect-error the themes are 'system', 'light' and 'dark'
    void apis.setTheme('sepia');
    // @ts-expect-error a bookmark is opened by its id, a number
    void apis.getBookmarkAPIs().openBookmark('Chapter 1');
    const manager = await viewer.getAnnotationManager();
    // @ts-expect-error a custom stamp needs its picture: addCustomStamp, not a mode
    void manager.startAnnotationMode('customstamp');
}

export function misuse(view: View): void {
    // @ts-expect-error a custom stamp is not a toolbar tool of its own ('stamp' covers it)
    void view.previewFile({ content: { arrayBuffer: new ArrayBuffer(1) } }, { annotationTools: ['customstamp'] });
    // @ts-expect-error divId is required
    new View({});
    // @ts-expect-error not an embed mode
    void view.previewFile({ content: { arrayBuffer: new ArrayBuffer(1) } }, { embedMode: 'POPUP' });
    // @ts-expect-error not an event
    view.registerCallback('EVENT_LISTENER', () => { }, { listenOn: ['NO_SUCH_EVENT'] });
    // @ts-expect-error a boolean
    view.registerCallback('EVENT_LISTENER', () => { }, { enableFilePreviewEvents: 'yes' });
    // @ts-expect-error not a callback type
    view.registerCallback('ANALYTICS_API', () => { });
    // @ts-expect-error polling needs a number of seconds
    view.registerCallback('STATUS_API', () => ({ code: 'SUCCESS' as const }), { filePollFrequency: '10' });
    // @ts-expect-error a file needs content
    void view.previewFile({ metaData: { fileName: 'a.pdf' } });
}
