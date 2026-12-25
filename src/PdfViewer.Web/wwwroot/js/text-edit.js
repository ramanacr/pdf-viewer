// Edit Text on the pages (Components/Viewer.TextEdit.cs). The paragraph editor runs in .NET (the
// desktop app's editor); this script gives it the keyboard, the pointer and the clipboard, and draws
// what it says on the edited page: the caret, the selection, and the paragraph as edited, first from
// the layout's character positions (canvas fillText) and then as the engine drew it.
//
// The keyboard goes through a hidden text field that has the focus while a paragraph is edited, so
// input methods, dead keys and mobile keyboards type into it, and the browser's own copy, cut and
// paste events carry the clipboard (no permission prompt). Nothing is sent over the network, and no
// document text is logged.

import { clickCount, fractionOf, inputKey, isDoubleTap, keyAction, typedText } from './text-input.js?v=2';

let app = null;            // DotNetObjectReference of the viewer component
let scroller = null;       // the element that scrolls the pages
let sink = null;           // the hidden text field that takes the keyboard while a paragraph is edited
let on = false;            // Edit Text is on
let state = null;          // what the editor last said to draw (see setTextEdit), or null
let live = null;           // { page, canvas, x, y, w, h, version }: the engine's drawing of the edited area
let pointer = null;        // { id, el, page } while a press on the edited paragraph selects
let moveQueued = null;
let fingerDown = null;     // { id, el, x, y, time } a finger's press, decided when it is lifted
let lastTap = null;        // { time, x, y } the last finger tap, for a double tap
let lastClick = null;      // { time, x, y, count } the last mouse or pen press, for double and triple clicks
let selectedText = '';     // what a copy or a cut puts on the clipboard
let composing = false;
const fontsAsked = new Set();   // canvas fonts asked to load once (a face that fails is not asked again)

/** A call into the viewer that never leaves a rejected promise behind (the viewer may be gone). */
function call(method, ...args) {
    app?.invokeMethodAsync(method, ...args).catch(() => {});
}

let observer = null;       // the ResizeObserver that draws the layer again when the pages resize

const sinkListeners = {
    keydown: e => onKeyDown(e),
    beforeinput: e => onBeforeInput(e),
    input: () => onInput(),
    compositionstart: () => { composing = true; },
    compositionupdate: () => draw(),
    compositionend: e => {
        composing = false;
        const text = typedText(sink.value || e.data);
        sink.value = '';
        if (text) call('OnTextInput', text);
        else draw();
    },
    copy: e => onClipboard(e, false),
    cut: e => onClipboard(e, true),
    paste: e => {
        e.preventDefault();
        e.stopPropagation();
        const text = e.clipboardData?.getData('text/plain');
        if (text) call('OnTextPaste', typedText(text));
    },
};
const pageListeners = { pointerdown: e => onPointerDown(e), pointermove: e => onPointerMove(e), pointerup: e => onPointerUp(e), pointercancel: e => onPointerUp(e) };

/** Starts the script: the hidden field and the pointer handlers of the pages (taken only while Edit Text is on). */
export function initTextEdit(dotnet, scrollerId) {
    disposeTextEdit();   // a viewer mounted again: its new pages element
    app = dotnet;
    scroller = document.getElementById(scrollerId);
    if (!scroller) return;
    sink = document.createElement('textarea');
    sink.className = 'text-sink';
    sink.setAttribute('aria-label', 'Paragraph text');
    sink.setAttribute('autocomplete', 'off');
    sink.setAttribute('autocapitalize', 'off');
    sink.setAttribute('spellcheck', 'false');
    sink.setAttribute('rows', '1');
    sink.tabIndex = -1;
    document.body.appendChild(sink);
    for (const [type, listener] of Object.entries(sinkListeners)) sink.addEventListener(type, listener);
    for (const [type, listener] of Object.entries(pageListeners)) scroller.addEventListener(type, listener, true);
    observer = new ResizeObserver(() => draw());
    observer.observe(scroller);
}

/** Ends the script: its listeners, the observer, the hidden field and the layers go, and nothing is kept. */
export function disposeTextEdit() {
    if (scroller) for (const [type, listener] of Object.entries(pageListeners)) scroller.removeEventListener(type, listener, true);
    observer?.disconnect();
    observer = null;
    if (sink) {
        for (const [type, listener] of Object.entries(sinkListeners)) sink.removeEventListener(type, listener);
        sink.remove();
    }
    removeLayers();
    if (scroller) delete scroller.dataset.textMode;
    app = scroller = sink = state = live = pointer = moveQueued = fingerDown = lastTap = lastClick = null;
    on = composing = false;
    selectedText = '';
}

/** Edit Text is on or off: the pages take a double-click or double tap on a paragraph to edit it. */
export function setTextMode(value) {
    on = !!value;
    if (scroller) scroller.dataset.textMode = on ? 'true' : 'false';
    if (!on) setTextEdit(null);
}

/**
 * What to draw for the paragraph being edited (JSON, or null when none): page, width and height of
 * the page as shown (points); caret [x1, y1, x2, y2] (bottom to top); selection [[8 numbers]];
 * glyphs [[text, x, y, angle, size, family, bold, italic, colour]]; backdrop [x, y, w, h]; modified;
 * version; night. All in points of the page as shown.
 */
export function setTextEdit(json) {
    const previous = state;
    state = json ? JSON.parse(json) : null;
    if (!state) {
        live = null;
        removeLayers();
        return;
    }
    if (previous && previous.page !== state.page) removeLayers();
    draw();
}

/** The text a copy or a cut of the editor puts on the clipboard (the selection). */
export function setTextSelection(text) {
    selectedText = text || '';
}

/** Takes the focus from the hidden field (an edit ended, and no other is starting). */
export function blurTextSink() {
    if (!sink || document.activeElement !== sink) return;
    sink.blur();
    document.getElementById('pages')?.focus({ preventScroll: true });   // the keyboard goes on from the pages
}

/** Gives the hidden field the focus (after the formatting bar took it). */
export function focusTextSink() {
    sink?.focus({ preventScroll: true });
}

/**
 * The engine's drawing of the edited area (BGRA in WebAssembly memory), at x, y, w, h points of the
 * page as shown, for editor version `version`: shown while the editor is at that version.
 */
export function setTextLive(page, view, width, height, x, y, w, h, version) {
    const bytes = view.slice();
    for (let i = 0; i < bytes.length; i += 4) { const b = bytes[i]; bytes[i] = bytes[i + 2]; bytes[i + 2] = b; }
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    canvas.getContext('2d').putImageData(new ImageData(new Uint8ClampedArray(bytes.buffer), width, height), 0, 0);
    live = { page, canvas, x, y, w, h, version };
    draw();
}

// ------------------------------------------------------------------ drawing

function pageElement(page) {
    return document.getElementById(`page-${page}`);
}

function removeLayers() {
    document.querySelectorAll('.text-edit-layer, .text-caret').forEach(el => el.remove());
}

function layerOf(el) {
    let canvas = el.querySelector(':scope > canvas.text-edit-layer');
    if (!canvas) {
        canvas = document.createElement('canvas');
        canvas.className = 'text-edit-layer';
        canvas.setAttribute('aria-hidden', 'true');
        el.appendChild(canvas);
    }
    let caret = el.querySelector(':scope > .text-caret');
    if (!caret) {
        caret = document.createElement('div');
        caret.className = 'text-caret';
        caret.setAttribute('aria-hidden', 'true');
        el.appendChild(caret);
    }
    return { canvas, caret };
}

function colour(c, night) {
    const v = night ? 1 - c : c;
    return Math.round(Math.min(1, Math.max(0, v)) * 255);
}

function draw() {
    if (!state) return;
    const el = pageElement(state.page);
    if (!el || !(state.width > 0)) return;
    const { canvas, caret } = layerOf(el);
    const dpr = window.devicePixelRatio || 1;
    const cssW = el.clientWidth, cssH = el.clientHeight;
    canvas.width = Math.max(1, Math.round(cssW * dpr));
    canvas.height = Math.max(1, Math.round(cssH * dpr));
    const ctx = canvas.getContext('2d');
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    const s = canvas.width / state.width;          // canvas pixels per point
    const css = cssW / state.width;                // CSS pixels per point
    if (state.modified) {
        if (live && live.page === state.page && live.version === state.version) {
            ctx.drawImage(live.canvas, live.x * s, live.y * s, live.w * s, live.h * s);
        } else {
            // The paragraph as it was is hidden, and the characters drawn where the layout puts them.
            const [bx, by, bw, bh] = state.backdrop;
            ctx.fillStyle = state.night ? '#000' : '#fff';
            ctx.fillRect(bx * s - 2, by * s - 2, bw * s + 4, bh * s + 4);
            for (const [text, x, y, angle, size, family, bold, italic, rgb] of state.glyphs) {
                ctx.save();
                ctx.translate(x * s, y * s);
                if (angle) ctx.rotate(angle * Math.PI / 180);
                ctx.font = `${italic ? 'italic ' : ''}${bold ? 'bold ' : ''}${size * s}px "${family}", "Liberation Sans", sans-serif`;
                // A bundled face not loaded yet: drawn again once it is (until then the fallback stands in).
                if (document.fonts && !fontsAsked.has(ctx.font) && !document.fonts.check(ctx.font)) {
                    fontsAsked.add(ctx.font);
                    document.fonts.load(ctx.font).then(() => draw(), () => {});
                }
                ctx.fillStyle = `rgb(${colour(rgb[0], state.night)},${colour(rgb[1], state.night)},${colour(rgb[2], state.night)})`;
                ctx.fillText(text, 0, 0);
                ctx.restore();
            }
        }
    }
    ctx.fillStyle = 'rgba(26, 115, 232, 0.3)';
    for (const q of state.selection) {
        ctx.beginPath();
        ctx.moveTo(q[0] * s, q[1] * s);
        for (let i = 2; i < 8; i += 2) ctx.lineTo(q[i] * s, q[i + 1] * s);
        ctx.closePath();
        ctx.fill();
    }
    if (state.caret) {
        const [x1, y1, x2, y2] = state.caret;
        const length = Math.hypot(x2 - x1, y2 - y1) * css;
        const angle = Math.atan2(y2 - y1, x2 - x1) * 180 / Math.PI + 90;
        caret.style.left = `${x1 * css}px`;
        caret.style.top = `${y1 * css}px`;
        caret.style.height = `${length}px`;
        caret.style.transform = `translate(-50%, -100%) rotate(${angle}deg)`;
        caret.style.transformOrigin = '50% 100%';
        caret.hidden = state.selection.length > 0;
        caret.style.background = state.night ? '#fff' : '#000';
        // The caret restarts its blink when it moves.
        caret.classList.remove('blink');
        void caret.offsetWidth;
        caret.classList.add('blink');
        // The field sits at the caret, so an input method's window and a phone's view follow it.
        const r = el.getBoundingClientRect();
        sink.style.left = `${r.left + window.scrollX + x1 * css}px`;
        sink.style.top = `${r.top + window.scrollY + y1 * css}px`;
        drawComposition(ctx, s, state.caret);
    } else {
        caret.hidden = true;
    }
}

/**
 * The text an input method is composing (not in the paragraph yet), at the caret along its line,
 * underlined over a backdrop, in the look typed text takes (state.typing).
 */
function drawComposition(ctx, s, [x1, y1, x2, y2]) {
    const text = composing && sink ? sink.value : '';
    if (!text) return;
    const [size, family, bold, italic, rgb] = state.typing ?? [12, 'Liberation Sans', false, false, [0, 0, 0]];
    // The caret runs from the line's bottom to its top: the baseline is about a fifth of the way up.
    const up = Math.atan2(y2 - y1, x2 - x1);
    const along = up + Math.PI / 2;
    const bx = x1 + (x2 - x1) * 0.2, by = y1 + (y2 - y1) * 0.2;
    ctx.save();
    ctx.translate(bx * s, by * s);
    ctx.rotate(along);
    ctx.font = `${italic ? 'italic ' : ''}${bold ? 'bold ' : ''}${size * s}px "${family}", "Liberation Sans", sans-serif`;
    const width = ctx.measureText(text).width;
    const height = Math.hypot(x2 - x1, y2 - y1) * s;
    ctx.fillStyle = state.night ? '#000' : '#fff';
    ctx.fillRect(0, -height * 0.8, width, height);
    ctx.fillStyle = `rgb(${colour(rgb[0], state.night)},${colour(rgb[1], state.night)},${colour(rgb[2], state.night)})`;
    ctx.fillText(text, 0, 0);
    ctx.fillRect(0, Math.max(1, size * s * 0.08), width, Math.max(1, s * 0.6));
    ctx.restore();
}

// ------------------------------------------------------------------ keyboard and clipboard

function onKeyDown(e) {
    const action = keyAction(e);
    if (!action) return;                     // typed text comes as input
    e.stopPropagation();                     // not the page's shortcuts
    if (action.clipboard) return;            // the copy, cut and paste events follow
    e.preventDefault();
    if (action.command) call('OnTextCommand', action.command);
    else call('OnTextKey', action.key, action.shift, action.ctrl);
}

function onBeforeInput(e) {
    // While an input method composes, its deletes and breaks are its own (they edit the composition).
    const key = inputKey(e.inputType, composing || e.isComposing);
    if (!key) return;
    e.preventDefault();
    if (key.startsWith('Ctrl')) call('OnTextKey', key.slice(4), false, true);
    else call('OnTextKey', key, false, false);
}

function onInput() {
    if (composing) {                         // the composed text comes at compositionend; meanwhile it is shown
        draw();
        return;
    }
    const text = typedText(sink.value);
    sink.value = '';
    if (text) call('OnTextInput', text);
}

function onClipboard(e, cut) {
    e.preventDefault();
    e.stopPropagation();
    if (!selectedText || !e.clipboardData) return;
    e.clipboardData.setData('text/plain', selectedText);
    if (cut) call('OnTextCommand', 'cut');
}

// ------------------------------------------------------------------ pointer

function onPointerDown(e) {
    if (!on || e.button !== 0) return;
    const el = e.target.closest?.('.page');
    if (!el) return;
    e.stopPropagation();                     // not the text selection or the annotation tools
    const page = Number(el.dataset.page);
    const inEdit = e.target.closest('.text-edit-area');
    if (e.pointerType === 'touch') {
        // A finger scrolls the pages (touch-action, app.css); a tap places the caret, a double tap on a
        // paragraph edits it. No mouse events after it: their mousedown would take the focus from the field.
        e.preventDefault();
        fingerDown = { id: e.pointerId, el, page, x: e.clientX, y: e.clientY, time: e.timeStamp, inEdit: !!inEdit, para: e.target.closest('.para-hit[data-para]') };
        return;
    }
    const [x, y] = fractionOf(el.getBoundingClientRect(), e.clientX, e.clientY);
    // Pointer events carry no click count: counted here.
    const clicks = clickCount(lastClick, { time: e.timeStamp, x: e.clientX, y: e.clientY });
    lastClick = { time: e.timeStamp, x: e.clientX, y: e.clientY, count: clicks };
    if (inEdit) {
        e.preventDefault();
        sink.focus({ preventScroll: true });
        pointer = { id: e.pointerId, el, page };
        scroller.setPointerCapture(e.pointerId);
        call('OnTextPointer', 'down', page, x, y, clicks, e.shiftKey);
        return;
    }
    const para = e.target.closest('.para-hit[data-para]');
    e.preventDefault();
    if (para && clicks >= 2) {
        sink.focus({ preventScroll: true });
        call('OnTextBegin', page, Number(para.dataset.para), x, y);
    } else if (state) {
        call('OnTextOutside');   // a click elsewhere on the pages keeps the edit
    }
}

function onPointerMove(e) {
    if (!pointer || pointer.id !== e.pointerId) return;
    e.stopPropagation();
    const queued = moveQueued !== null;
    moveQueued = fractionOf(pointer.el.getBoundingClientRect(), e.clientX, e.clientY);
    if (queued) return;
    requestAnimationFrame(() => {
        if (!pointer || moveQueued === null) { moveQueued = null; return; }
        const [x, y] = moveQueued;
        moveQueued = null;
        call('OnTextPointer', 'move', pointer.page, x, y, 1, true);
    });
}

function onPointerUp(e) {
    if (pointer && pointer.id === e.pointerId) {
        e.stopPropagation();
        pointer = null;
        moveQueued = null;
        return;
    }
    const f = fingerDown;
    if (!f || f.id !== e.pointerId) return;
    fingerDown = null;
    if (e.type !== 'pointerup' || Math.abs(e.clientX - f.x) > 10 || Math.abs(e.clientY - f.y) > 10) return;   // a scroll
    e.stopPropagation();
    const now = { time: e.timeStamp, x: e.clientX, y: e.clientY };
    const double = isDoubleTap(lastTap, now);
    lastTap = double ? null : now;
    const [x, y] = fractionOf(f.el.getBoundingClientRect(), e.clientX, e.clientY);
    // Focused in the tap itself, so that a phone shows its keyboard.
    if (f.inEdit) {
        sink.focus({ preventScroll: true });
        call('OnTextPointer', 'down', f.page, x, y, double ? 2 : 1, false);
    } else if (f.para && double) {
        sink.focus({ preventScroll: true });
        call('OnTextBegin', f.page, Number(f.para.dataset.para), x, y);
    } else if (state && !double) {
        call('OnTextOutside');
    }
}
