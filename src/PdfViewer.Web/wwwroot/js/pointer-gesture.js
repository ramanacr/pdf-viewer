// The pointer rules of the annotation tools that do not need a page: when a press is a tap, when two
// presses are a double-click, which polygon point a finger tapped, the fingers on the pages, and a
// shape's points as a vertex handle is dragged.
// viewer.js uses them for the mouse, the pen and touch (Pointer Events); tests/sdk/pointer-gesture.test.mjs
// runs them in Node. The page's touch-action (app.css) decides what the browser does with a finger:
// with the Select tool it scrolls and zooms; with any other tool the viewer takes the finger.

/** CSS pixels a finger may move and still tap. */
export const TapSlop = 10;

/** The smallest touch target, in CSS pixels: a finger tapped a point when it is within half of it. */
export const TouchTarget = 44;

/** A tool takes a finger on a page (it draws, places or marks text); only Select leaves it to the browser. */
export function takesTouch(tool) {
    return tool !== 'select';
}

/** A press at start (clientX, clientY) that ends at (x, y) is a tap: it did not move further than the slop. */
export function isTap(start, x, y, slop = TapSlop) {
    return !!start && Math.abs(x - start.x) <= slop && Math.abs(y - start.y) <= slop;
}

/**
 * The second press of a mouse or pen double-click: within 400 ms of the last one and less than 8 px
 * (across plus down) from it. last and now: { time, x, y } (event time stamp, client pixels).
 */
export function isDoubleClick(last, now) {
    return !!last && now.time - last.time < 400 && Math.abs(now.x - last.x) + Math.abs(now.y - last.y) < 8;
}

/**
 * The point of points ([x0, y0, x1, y1, …], fractions of the page) that (x, y) is within radius CSS
 * pixels of, on a page shown width x height CSS pixels: the first one or the last one (the two a
 * finger ends a shape on), the nearer of the two; -1 when neither.
 */
export function endPointNear(points, width, height, x, y, radius = TouchTarget / 2) {
    const n = Math.floor(points.length / 2);
    if (n === 0 || !(width > 0) || !(height > 0)) return -1;
    let best = -1, distance = radius;
    for (const i of n === 1 ? [0] : [0, n - 1]) {
        const d = Math.hypot((points[2 * i] - x) * width, (points[2 * i + 1] - y) * height);
        if (d <= distance) { best = i; distance = d; }
    }
    return best;
}

/**
 * What a finger's tap at (x, y) does to a polygon or polyline being drawn (points as for
 * endPointNear): 'finish' on its first or last point once the shape has enough points (a polygon 3,
 * a polyline 2), 'ignore' on them before that (no point twice), else 'add'.
 */
export function polyTap(tool, points, width, height, x, y) {
    if (endPointNear(points, width, height, x, y) < 0) return 'add';
    return points.length / 2 >= (tool === 'polygon' ? 3 : 2) ? 'finish' : 'ignore';
}

/**
 * The fingers on the pages. One finger draws; a second one makes it a gesture until every finger is
 * up: the stroke or shape being drawn is dropped and the fingers scroll the pages together.
 * Mouse and pen presses are not counted: they are never more than one.
 */
export class FingerTracker {
    constructor() {
        this.fingers = new Map();   // pointerId -> { x, y }
        this.gesture = false;       // two fingers were down since the first one
    }

    get count() { return this.fingers.size; }

    /**
     * A pointer went down. Returns 'single' for the press that may draw, 'gesture' when it made
     * (or is part of) a gesture of two or more fingers. A primary touch starts afresh: a finger
     * whose release the page never saw (its element went away) is not counted for ever.
     */
    down(id, type, x, y, isPrimary) {
        if (type !== 'touch') return 'single';
        if (isPrimary) { this.fingers.clear(); this.gesture = false; }
        this.fingers.set(id, { x, y });
        if (this.fingers.size >= 2) this.gesture = true;
        return this.gesture ? 'gesture' : 'single';
    }

    /** A finger moved: the distance [dx, dy] the fingers' centre moved while in a gesture, else null. */
    move(id, x, y) {
        const f = this.fingers.get(id);
        if (!f) return null;
        const n = this.fingers.size;
        const dx = x - f.x, dy = y - f.y;
        f.x = x;
        f.y = y;
        return this.gesture && n >= 2 ? [dx / n, dy / n] : null;
    }

    /** A pointer went up or was cancelled. The gesture ends with the last finger. */
    up(id) {
        this.fingers.delete(id);
        if (this.fingers.size === 0) this.gesture = false;
    }
}

/**
 * Which pointer an action belongs to. owner: { id, type } of the pointer that began the action in
 * progress (a stroke, a dragged shape, a move, a text selection, a finger's tap), or null. Returns
 * what a new press of pointer type `type` does:
 * - 'take': nothing is in progress (or it is a further finger, which FingerTracker makes a gesture);
 * - 'ignore': a finger while a pen or a mouse draws (a palm resting on the screen);
 * - 'replace': a pen or a mouse while a finger draws (the pen wins), or a new first finger or a
 *   second mouse or pen press while the owner's release was never seen; what the owner began is dropped.
 */
export function pressDecision(owner, type, isPrimary) {
    if (!owner) return 'take';
    if (type === 'touch') {
        if (owner.type !== 'touch') return 'ignore';
        return isPrimary ? 'replace' : 'take';
    }
    return 'replace';
}

/** A move, release or cancel of pointer id belongs to the action in progress (or there is none). */
export function ownsEvent(owner, id) {
    return !owner || owner.id === id;
}

/**
 * A finger's tap within ms of a finger ending a polygon or polyline (at finishedAt, event time
 * stamps) is dropped: it is the second tap of a double-tap whose first tap already ended the shape,
 * and must not begin a new one.
 */
export function tapSuppressed(finishedAt, now, ms = 400) {
    return typeof finishedAt === 'number' && now >= finishedAt && now - finishedAt < ms;
}

/**
 * A shape's points ([x0, y0, x1, y1, …], fractions of the page) with point index moved to (x, y),
 * kept on the page (0 to 1): the live preview of a vertex handle being dragged, and the point given
 * to the viewer on release. A copy; the points given are not changed. An index that is not one of
 * the points gives the points unchanged.
 */
export function withPointMoved(points, index, x, y) {
    const moved = Array.from(points);
    if (!Number.isInteger(index) || index < 0 || 2 * index + 1 >= moved.length) return moved;
    const clamp = v => (Number.isFinite(v) ? Math.min(1, Math.max(0, v)) : 0);
    moved[2 * index] = clamp(x);
    moved[2 * index + 1] = clamp(y);
    return moved;
}

/** A press that moved more than slop CSS pixels on either axis is a drag (a handle's or an annotation's), not a click. */
export function isDrag(dx, dy, slop = 3) {
    return Math.abs(dx) > slop || Math.abs(dy) > slop;
}

/**
 * A stamp's corners ([x0, y0, … x3, y3], CSS pixels, in order around it) with corner index dragged to
 * (x, y): the stamp is scaled as a whole, the opposite corner stays, and it stays on a page of the
 * given size (one that reaches past an edge already may stay as large as it is). minSide is the
 * least length of its shorter side.
 */
export function stampScaled(corners, index, x, y, width, height, minSide = 8) {
    const at = i => [corners[2 * i], corners[2 * i + 1]];
    const [ox, oy] = at((index + 2) % 4), [cx, cy] = at(index);
    const vx = cx - ox, vy = cy - oy;
    const square = vx * vx + vy * vy;
    if (!(square > 0)) return { factor: 1, corners: Array.from(corners) };
    const side = Math.min(Math.hypot(corners[2] - corners[0], corners[3] - corners[1]), Math.hypot(corners[4] - corners[2], corners[5] - corners[3]));
    let most = Infinity;
    for (let i = 0; i < 4; i++) {
        const [px, py] = at(i);
        const dx = px - ox, dy = py - oy;
        if (dx > 1e-6) most = Math.min(most, (width - ox) / dx); else if (dx < -1e-6) most = Math.min(most, ox / -dx);
        if (dy > 1e-6) most = Math.min(most, (height - oy) / dy); else if (dy < -1e-6) most = Math.min(most, oy / -dy);
    }
    let factor = ((x - ox) * vx + (y - oy) * vy) / square;
    if (!Number.isFinite(factor)) factor = 1;
    factor = Math.min(Math.max(1, most), Math.max(Math.min(1, minSide / Math.max(side, 1e-6)), factor));
    return { factor, corners: corners.map((v, i) => (i % 2 === 0 ? ox + (v - ox) * factor : oy + (v - oy) * factor)) };
}

/** A stamp's corners (CSS pixels) turned clockwise on the screen by degrees about their centre. */
export function stampTurned(corners, degrees) {
    const cx = (corners[0] + corners[2] + corners[4] + corners[6]) / 4, cy = (corners[1] + corners[3] + corners[5] + corners[7]) / 4;
    const t = degrees * Math.PI / 180, c = Math.cos(t), s = Math.sin(t);
    const turned = [];
    for (let i = 0; i < 8; i += 2) {
        const dx = corners[i] - cx, dy = corners[i + 1] - cy;
        turned.push(cx + dx * c - dy * s, cy + dx * s + dy * c);
    }
    return turned;
}

/** Degrees in [0, 360), drawn to a multiple of 15 within 4 of it (ViewerEditSession.SnapStampTurn). */
export function snapTurn(degrees) {
    if (!Number.isFinite(degrees)) return 0;
    const d = ((degrees % 360) + 360) % 360, near = Math.round(d / 15) * 15;
    return Math.abs(d - near) <= 4 ? near % 360 : d;
}

/** What an arrow key does to a handle, in CSS pixels (or degrees): [dx, dy], larger with Shift; null for another key. */
export function arrowStep(key, shift) {
    const n = shift ? 10 : 1;
    switch (key) {
        case 'ArrowLeft': return [-n, 0];
        case 'ArrowRight': return [n, 0];
        case 'ArrowUp': return [0, -n];
        case 'ArrowDown': return [0, n];
        default: return null;
    }
}
