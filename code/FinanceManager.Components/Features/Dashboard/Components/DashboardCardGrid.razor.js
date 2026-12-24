// Pointer and keyboard side of the card grid's arrange mode. The component owns the card order and the row
// layout, so a drag only reports "this card takes the place of that one"; the component re-renders and the
// tiles slide from their old places to the new ones.
// A board with data-arrange-list is a single column of rows (the answer order of the AI providers): only the grip drags,
// the dragged row stays in its column, and the row at the pointer's height counts, wherever the pointer is beside it.
const boards = new Map();
const hiddenArea = "#hidden";
const slideMs = 170;
const liftDistance = 4;
const scrollEdge = 72;

const isList = board => board.hasAttribute("data-arrange-list");
const tiles = board => [...board.querySelectorAll("[data-card-id]")];
const tileOf = (board, id) => tiles(board).find(tile => tile.dataset.cardId === id);
const places = board => new Map(tiles(board).map(tile => [tile.dataset.cardId, tile.getBoundingClientRect()]));

export function attach(board, component) {
    detach(board);
    const controller = new AbortController();
    const state = { board, component, controller, drag: null, change: null, slidingUntil: 0, slides: new WeakMap(), remembered: null };
    const listen = (target, type, handler) => target.addEventListener(type, handler, { signal: controller.signal });
    boards.set(board, state);
    listen(board, "pointerdown", event => press(state, event));
    listen(board, "keydown", event => step(state, event));
    listen(window, "pointermove", event => move(state, event));
    listen(window, "pointerup", event => drop(state, event));
    listen(window, "pointercancel", event => drop(state, event));
}

export function detach(board) {
    // A board that already left the page no longer resolves to its element, so it is matched by being gone.
    for (const [element, state] of boards) {
        if (element !== board && element.isConnected) continue;
        state.controller.abort();
        state.drag?.ghost?.remove();
        state.drag = null;
        boards.delete(element);
    }
}

// A button is about to change the layout: note where every tile is, for slide() to start from.
export function remember(board) {
    const state = boards.get(board);
    if (state) state.remembered = places(board);
}

export function slide(board, focusId) {
    const state = boards.get(board);
    if (!state?.remembered) return;
    slideFrom(state, state.remembered);
    state.remembered = null;
    // The pressed button left with its tile; its counterpart on the same card takes the focus over.
    if (focusId) tileOf(board, focusId)?.querySelector("[data-arrange-action]")?.focus({ preventScroll: true });
}

function slideFrom(state, before) {
    if (matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    const style = getComputedStyle(state.board);
    const easing = style.getPropertyValue("--fm-ease").trim() || "ease-out";
    const list = isList(state.board);
    const duration = list ? parseFloat(style.getPropertyValue("--fm-motion-glide")) || slideMs : slideMs;
    // A list does not wait for the last slide, so rows continue from where they are seen.
    if (list) tiles(state.board).forEach(tile => state.slides.get(tile)?.cancel());
    for (const tile of tiles(state.board)) {
        const from = before.get(tile.dataset.cardId);
        const to = tile.getBoundingClientRect();
        if (!from || (from.left === to.left && from.top === to.top)) continue;
        state.slides.set(tile, tile.animate(
            [{ transform: `translate(${from.left - to.left}px, ${from.top - to.top}px)` }, { transform: "none" }], { duration, easing }));
    }
    if (!list) state.slidingUntil = performance.now() + slideMs;
}

// Runs one change of the order in the component and slides the tiles to the outcome.
async function apply(state, change) {
    const before = places(state.board);
    state.change = change();
    try {
        await state.change;
    } finally {
        state.change = null;
    }
    markLifted(state);
    if (state.drag?.ghost) copyNumber(state);
    slideFrom(state, before);
}

// The dragged row shows the number it would get here.
function copyNumber({ board, drag }) {
    const number = tileOf(board, drag.id)?.querySelector("[data-arrange-number]");
    if (number) drag.ghost.querySelector("[data-arrange-number]")?.replaceWith(number.cloneNode(true));
}

function press(state, event) {
    const tile = event.target.closest("[data-card-id]");
    if (state.drag || !tile || event.button !== 0 || event.target.closest("[data-arrange-action], [data-arrange-width]")) return;
    // A finger drags by the grip (or a hidden card's name) only; anywhere else it scrolls the page.
    if ((event.pointerType === "touch" || isList(state.board)) && !event.target.closest("[data-arrange-grip]")) return;
    const box = tile.getBoundingClientRect();
    state.drag = {
        id: tile.dataset.cardId, pointer: event.pointerId, startX: event.clientX, startY: event.clientY,
        x: event.clientX, y: event.clientY, offsetX: event.clientX - box.left, offsetY: event.clientY - box.top,
        left: isList(state.board) ? box.left : null, ghost: null, last: null, owed: false
    };
}

function move(state, event) {
    const drag = state.drag;
    if (!drag || event.pointerId !== drag.pointer) return;
    drag.x = event.clientX;
    drag.y = event.clientY;
    if (!drag.ghost) {
        if (Math.hypot(drag.x - drag.startX, drag.y - drag.startY) < liftDistance) return;
        lift(state);
    }
    follow(drag);
    settle(state);
}

function lift(state) {
    const drag = state.drag;
    const tile = tileOf(state.board, drag.id);
    const box = tile.getBoundingClientRect();
    // The ghost lives outside the component's DOM, which re-renders while the card is dragged.
    drag.ghost = tile.cloneNode(true);
    drag.ghost.removeAttribute("data-card-id");
    drag.ghost.classList.add("arrange-ghost");
    drag.ghost.setAttribute("aria-hidden", "true");
    drag.ghost.inert = true;
    Object.assign(drag.ghost.style, {
        position: "fixed", zIndex: "2000", margin: "0", pointerEvents: "none",
        width: `${box.width}px`, height: `${box.height}px`
    });
    document.body.append(drag.ghost);
    // The pressed tile can be replaced mid-drag; the board stays, so it receives the rest of the gesture.
    state.board.setPointerCapture(drag.pointer);
    state.board.style.cursor = "grabbing";
    markLifted(state);
    requestAnimationFrame(() => scrollAtEdge(state, drag));
}

function markLifted(state) {
    for (const tile of tiles(state.board))
        tile.classList.toggle("arrange-lifted", !!state.drag?.ghost && tile.dataset.cardId === state.drag.id);
}

function follow(drag) {
    drag.ghost.style.left = `${drag.left ?? drag.x - drag.offsetX}px`;
    drag.ghost.style.top = `${drag.y - drag.offsetY}px`;
}

// Gives the dragged card the place under the pointer. While a change runs or tiles still slide, what is under
// the pointer is about to move away, so the check is owed and repeated afterwards.
async function settle(state) {
    const drag = state.drag;
    if (!drag?.ghost) return;
    const wait = state.slidingUntil - performance.now();
    if (state.change || wait > 0) {
        if (!drag.owed) setTimeout(() => { if (state.drag === drag && drag.owed) { drag.owed = false; settle(state); } }, Math.max(wait, 16));
        drag.owed = true;
        return;
    }
    await placeAtPointer(state);
}

async function placeAtPointer(state) {
    const drag = state.drag;
    const target = targetAt(state.board, drag.x, drag.y);
    // The same target is not taken twice in a row: rows re-fill after a move, so another card may slide under
    // a resting pointer, and the two would keep swapping.
    if (!target || target === drag.last) return;
    drag.last = target === drag.id ? null : target;
    if (target === hiddenArea) await apply(state, () => state.component.invokeMethodAsync("HideCardAsync", drag.id));
    else if (target !== drag.id) await apply(state, () => state.component.invokeMethodAsync("PlaceCardAsync", drag.id, target));
}

function targetAt(board, x, y) {
    if (isList(board)) return rowAt(board, y);
    // In the gap between two tiles, the tile next to it counts.
    for (const [dx, dy] of [[0, 0], [-6, 0], [6, 0], [0, -6], [0, 6]]) {
        const element = document.elementFromPoint(x + dx, y + dy);
        if (!element || !board.contains(element)) continue;
        if (element.closest("[data-arrange-hidden]")) return hiddenArea;
        const id = element.closest("[data-card-id]")?.dataset.cardId ?? element.closest("[data-arrange-after]")?.dataset.arrangeAfter;
        if (id) return id;
    }
    return null;
}

// Above the first row counts as the first, below the last as the last. Reads the layout, not where a sliding row is seen.
function rowAt(board, y) {
    const rows = tiles(board);
    const top = board.getBoundingClientRect().top - rows[0].offsetTop;
    return (rows.find(row => y < top + row.offsetTop + row.offsetHeight) ?? rows.at(-1)).dataset.cardId;
}

async function drop(state, event) {
    const drag = state.drag;
    if (!drag || event.pointerId !== drag.pointer) return;
    if (!drag.ghost) {
        state.drag = null;
        return;
    }

    // A quick flick ends before the last check ran, so finish it at the place where the card was dropped.
    await state.change;
    if (state.drag !== drag) return;
    if (drag.owed) {
        drag.owed = false;
        state.board.getAnimations({ subtree: true }).forEach(animation => animation.cancel());
        await placeAtPointer(state);
        if (state.drag !== drag) return;
    }
    state.drag = null;
    const before = places(state.board).set(drag.id, drag.ghost.getBoundingClientRect());
    drag.ghost.remove();
    state.board.style.cursor = "";
    markLifted(state);
    // In a list the row slides from the pointer into its place; a card is dropped where it already is.
    if (isList(state.board)) slideFrom(state, before);
    await state.component.invokeMethodAsync("DropCard", drag.id);
}

async function step(state, event) {
    const grip = event.target.closest("[data-arrange-grip]");
    const direction = { ArrowUp: -1, ArrowLeft: -1, ArrowDown: 1, ArrowRight: 1 }[event.key];
    if (!grip || !direction || (isList(state.board) && !/Up|Down/.test(event.key))) return;
    event.preventDefault();
    if (state.change || state.drag) return;
    const id = grip.closest("[data-card-id]").dataset.cardId;
    await apply(state, () => state.component.invokeMethodAsync("StepCardAsync", id, direction));
    // Moving the tile in the page drops its focus.
    const moved = tileOf(state.board, id);
    moved?.querySelector("[data-arrange-grip]")?.focus({ preventScroll: true });
    moved?.scrollIntoView({ block: "nearest" });
}

// Scrolls the page while the card is held near the top or bottom of the window.
function scrollAtEdge(state, drag) {
    if (state.drag !== drag) return;
    const top = document.querySelector(".mud-appbar")?.getBoundingClientRect().bottom ?? 0;
    const above = top + scrollEdge - drag.y;
    const below = drag.y - (window.innerHeight - scrollEdge);
    const distance = above > 0 ? -above : below > 0 ? below : 0;
    if (distance) {
        const scroller = scrollerOf(state.board);
        const start = scroller.scrollTop;
        // Instant, because the page's smooth scrolling would report the old position below.
        scroller.scrollBy({ top: Math.sign(distance) * Math.ceil(Math.min(Math.abs(distance), scrollEdge) / 6), behavior: "instant" });
        if (scroller.scrollTop !== start) settle(state);
    }
    requestAnimationFrame(() => scrollAtEdge(state, drag));
}

function scrollerOf(element) {
    for (let parent = element.parentElement; parent && parent !== document.body; parent = parent.parentElement)
        if (/auto|scroll/.test(getComputedStyle(parent).overflowY) && parent.scrollHeight > parent.clientHeight) return parent;
    return document.scrollingElement;
}
