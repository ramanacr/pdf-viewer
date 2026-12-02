// The keyboard and input rules of the web viewer's Edit Text (src/PdfViewer.Web/wwwroot/js/text-input.js,
// used by text-edit.js): which keys go to the paragraph editor, which end the edit, what a mobile
// keyboard's input events mean, and double taps. What the browser does with the hidden text field
// (focus, input methods, the clipboard events) is not run here. Run with `node --test tests/sdk`.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

// Loaded as a module from its text, as pointer-gesture.test.mjs does.
const moduleText = readFileSync(new URL('../../src/PdfViewer.Web/wwwroot/js/text-input.js', import.meta.url), 'utf8');
const { clickCount, fractionOf, inputKey, isDoubleTap, keyAction, typedText } = await import('data:text/javascript,' + encodeURIComponent(moduleText));

const key = (k, mods = {}) => ({ key: k, ctrlKey: false, metaKey: false, shiftKey: false, altKey: false, isComposing: false, keyCode: 0, ...mods });

test('moves, deletes and breaks go to the editor, with Shift and Ctrl', () => {
    assert.deepEqual(keyAction(key('ArrowLeft')), { key: 'Left', shift: false, ctrl: false });
    assert.deepEqual(keyAction(key('ArrowRight', { shiftKey: true, ctrlKey: true })), { key: 'Right', shift: true, ctrl: true });
    assert.deepEqual(keyAction(key('Home', { metaKey: true })), { key: 'Home', shift: false, ctrl: true });
    assert.deepEqual(keyAction(key('Backspace', { ctrlKey: true })), { key: 'Backspace', shift: false, ctrl: true });
    assert.deepEqual(keyAction(key('Delete')), { key: 'Delete', shift: false, ctrl: false });
    // Enter is a new paragraph, Shift+Enter a line break (the editor decides by the Shift it is given).
    assert.deepEqual(keyAction(key('Enter')), { key: 'Enter', shift: false, ctrl: false });
    assert.deepEqual(keyAction(key('Enter', { shiftKey: true })), { key: 'Enter', shift: true, ctrl: false });
    assert.deepEqual(keyAction(key('Tab')), { key: 'Tab', shift: false, ctrl: false });
});

test('Ctrl+Enter keeps the edit, Esc drops it', () => {
    assert.deepEqual(keyAction(key('Enter', { ctrlKey: true })), { command: 'commit' });
    assert.deepEqual(keyAction(key('Enter', { metaKey: true })), { command: 'commit' });
    assert.deepEqual(keyAction(key('Escape')), { command: 'cancel' });
});

test('Ctrl letters are the editor\'s commands; the clipboard keys are left to the browser', () => {
    for (const letter of ['a', 'b', 'i', 'l', 'e', 'r', 'j', 'z', 'y'])
        assert.deepEqual(keyAction(key(letter, { ctrlKey: true })), { key: letter.toUpperCase(), shift: false, ctrl: true }, letter);
    assert.deepEqual(keyAction(key('Z', { ctrlKey: true, shiftKey: true })), { key: 'Z', shift: true, ctrl: true });
    for (const letter of ['c', 'x', 'v', 'V']) assert.deepEqual(keyAction(key(letter, { ctrlKey: true })), { clipboard: true }, letter);
    // Other Ctrl letters (Ctrl+S saves, Ctrl+F finds) are the page's.
    assert.equal(keyAction(key('s', { ctrlKey: true })), null);
});

test('typed letters, Alt combinations and an input method\'s keys are not taken', () => {
    assert.equal(keyAction(key('a')), null);
    assert.equal(keyAction(key('é')), null);
    assert.equal(keyAction(key('ArrowLeft', { altKey: true })), null);
    assert.equal(keyAction(key('Backspace', { isComposing: true })), null);
    assert.equal(keyAction(key('Unidentified', { keyCode: 229 })), null);
    assert.equal(keyAction(null), null);
});

test('a mobile keyboard\'s deletes and breaks come as input types', () => {
    assert.equal(inputKey('deleteContentBackward'), 'Backspace');
    assert.equal(inputKey('deleteContentForward'), 'Delete');
    assert.equal(inputKey('deleteWordBackward'), 'CtrlBackspace');
    assert.equal(inputKey('deleteWordForward'), 'CtrlDelete');
    assert.equal(inputKey('insertParagraph'), 'Enter');
    assert.equal(inputKey('insertLineBreak'), 'Enter'); // a text field's Enter from a phone keyboard
    assert.equal(inputKey('insertText'), null);
    assert.equal(inputKey('insertCompositionText'), null);
});

test('while an input method composes, its deletes and breaks are its own', () => {
    for (const type of ['deleteContentBackward', 'deleteContentForward', 'deleteWordBackward', 'insertParagraph', 'insertLineBreak'])
        assert.equal(inputKey(type, true), null, type);
    assert.equal(inputKey('deleteContentBackward', false), 'Backspace');
});

test('typed text keeps its characters, its line breaks as \\n', () => {
    assert.equal(typedText('Café'), 'Café');
    assert.equal(typedText('a\r\nb\rc'), 'a\nb\nc');
    assert.equal(typedText(undefined), '');
});

test('a double tap is two taps close in time and place', () => {
    const first = { time: 1000, x: 100, y: 100 };
    assert.equal(isDoubleTap(first, { time: 1300, x: 110, y: 115 }), true);
    assert.equal(isDoubleTap(first, { time: 1400, x: 100, y: 100 }), false);
    assert.equal(isDoubleTap(first, { time: 1200, x: 130, y: 100 }), false);
    assert.equal(isDoubleTap(null, first), false);
});

test('a point of a page as fractions of it, clamped', () => {
    const rect = { left: 10, top: 20, width: 200, height: 100 };
    assert.deepEqual(fractionOf(rect, 110, 70), [0.5, 0.5]);
    assert.deepEqual(fractionOf(rect, 0, 500), [0, 1]);
    assert.deepEqual(fractionOf({ left: 0, top: 0, width: 0, height: 0 }, 5, 5), [0, 0]);
});

test('presses close in time and place count as double and triple clicks', () => {
    const first = { time: 1000, x: 50, y: 50 };
    assert.equal(clickCount(null, first), 1);
    const second = clickCount({ ...first, count: 1 }, { time: 1200, x: 53, y: 52 });
    assert.equal(second, 2);
    assert.equal(clickCount({ time: 1200, x: 53, y: 52, count: 2 }, { time: 1400, x: 53, y: 52 }), 3);
    assert.equal(clickCount({ ...first, count: 1 }, { time: 1600, x: 50, y: 50 }), 1);
    assert.equal(clickCount({ ...first, count: 1 }, { time: 1100, x: 60, y: 50 }), 1);
});
