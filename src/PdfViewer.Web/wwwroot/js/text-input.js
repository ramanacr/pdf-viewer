// The keyboard and input rules of Edit Text that do not need a page: which key goes to the paragraph
// editor (in .NET, the same editor as the desktop app's), which ends the edit, what an input event
// of the hidden text field means (mobile keyboards often send no usable key), and when two taps are
// a double tap. text-edit.js uses them; tests/sdk/text-input.test.mjs runs them in Node.

/** Keys the paragraph editor takes, by KeyboardEvent.key, with or without Ctrl. */
const EditorKeys = {
    ArrowLeft: 'Left', ArrowRight: 'Right', ArrowUp: 'Up', ArrowDown: 'Down', Home: 'Home', End: 'End',
    Backspace: 'Backspace', Delete: 'Delete', Enter: 'Enter', Tab: 'Tab',
};

/** Letters that are editor commands with Ctrl (or Cmd): select all, bold, italic, the alignments, undo and redo. */
const CtrlLetters = new Set(['a', 'b', 'i', 'l', 'e', 'r', 'j', 'z', 'y']);

/**
 * What a key press in the text field does: { command: 'commit' | 'cancel' }, { key, shift, ctrl }
 * for the paragraph editor, { clipboard: true } for Ctrl+C, X and V (left to the browser, whose copy,
 * cut and paste events carry the text without a permission prompt), or null (typed text, which comes
 * as input; and Alt combinations, which the browser and the system keep).
 * e: { key, ctrlKey, metaKey, shiftKey, altKey, isComposing, keyCode }.
 */
export function keyAction(e) {
    if (!e || e.isComposing || e.keyCode === 229) return null;   // an input method is composing: it has the keys
    const ctrl = !!(e.ctrlKey || e.metaKey);
    if (e.altKey) return null;
    if (e.key === 'Escape') return { command: 'cancel' };
    if (e.key === 'Enter' && ctrl) return { command: 'commit' };
    const key = EditorKeys[e.key];
    if (key) return { key, shift: !!e.shiftKey, ctrl };
    if (ctrl && typeof e.key === 'string' && e.key.length === 1) {
        const letter = e.key.toLowerCase();
        if (letter === 'c' || letter === 'x' || letter === 'v') return { clipboard: true };
        if (CtrlLetters.has(letter)) return { key: letter.toUpperCase(), shift: !!e.shiftKey, ctrl: true };
    }
    return null;
}

/**
 * The editor key an input event stands for when it removes or breaks text (a mobile keyboard's
 * Backspace often has no key code): 'Backspace', 'Delete', 'CtrlBackspace', 'CtrlDelete' or 'Enter',
 * or null for an insertion (whose text comes from the field), anything else, or any input while an
 * input method composes (composing).
 */
export function inputKey(inputType, composing = false) {
    // An input method's deletes and breaks while it composes edit its composition, not the paragraph.
    if (composing) return null;
    switch (inputType) {
        case 'deleteContentBackward': return 'Backspace';
        case 'deleteContentForward': return 'Delete';
        case 'deleteWordBackward': return 'CtrlBackspace';
        case 'deleteWordForward': return 'CtrlDelete';
        // A text field reports a phone keyboard's Enter as a line break: it ends the paragraph, as Enter does.
        case 'insertParagraph': return 'Enter';
        case 'insertLineBreak': return 'Enter';
        default: return null;
    }
}

/** Text typed into the field as the editor takes it: line breaks of any kind as '\n', nothing else changed. */
export function typedText(value) {
    return typeof value === 'string' ? value.replace(/\r\n?/g, '\n') : '';
}

/**
 * The second tap of a finger's double tap: within 400 ms of the last one and at most 24 CSS px from
 * it (a finger lands less precisely than a mouse). last and now: { time, x, y }.
 */
export function isDoubleTap(last, now) {
    return !!last && now.time - last.time < 400 && Math.hypot(now.x - last.x, now.y - last.y) <= 24;
}

/**
 * The click count of a mouse or pen press (pointer events carry none): one more than the last press's
 * when it was within 500 ms and 6 CSS px of it, else 1. last: { time, x, y, count } or null; now: { time, x, y }.
 */
export function clickCount(last, now) {
    return last && now.time - last.time < 500 && Math.abs(now.x - last.x) <= 6 && Math.abs(now.y - last.y) <= 6 ? last.count + 1 : 1;
}

/** A point of a page element as fractions of it: [x, y], each 0..1 (clamped). rect: the element's client rectangle. */
export function fractionOf(rect, clientX, clientY) {
    if (!rect || !(rect.width > 0) || !(rect.height > 0)) return [0, 0];
    const clamp = v => Math.min(1, Math.max(0, v));
    return [clamp((clientX - rect.left) / rect.width), clamp((clientY - rect.top) / rect.height)];
}
