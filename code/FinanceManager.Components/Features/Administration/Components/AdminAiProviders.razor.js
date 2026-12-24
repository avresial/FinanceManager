// Shows where things went on the AI providers page: what moved slides from where it was seen, new rows fade in and
// removed rows fade out while the others close the gap. The page re-renders itself; it calls remember() before a change
// and slide() after it. Everything that can move carries data-flip, everything that can get the focus data-focus.
const pages = new Map();
const calm = matchMedia("(prefers-reduced-motion: reduce)");

const token = (root, name) => getComputedStyle(root).getPropertyValue(`--fm-${name}`).trim();
const duration = (root, name) => parseFloat(token(root, `motion-${name}`));
const moving = root => [...root.querySelectorAll("[data-flip]")];
const seenAt = element => element.getBoundingClientRect().top + window.scrollY;
const find = (root, id) => [...root.querySelectorAll("[data-focus]")].find(element => element.dataset.focus === id);

export function attach(root) {
    const controller = new AbortController();
    pages.set(root, { controller, before: null, focused: null, slides: new Map() });
    // A held Enter must not run on into the button that gets the focus next.
    root.addEventListener("keydown", event => { if (event.repeat && event.key === "Enter") event.preventDefault(); },
        { signal: controller.signal });
}

export function detach(root) {
    // A page that already left the document no longer resolves to its element, so it is matched by being gone.
    for (const [element, page] of pages) {
        if (element !== root && element.isConnected) continue;
        page.controller.abort();
        document.documentElement.style.overflowAnchor = "";
        pages.delete(element);
    }
}

export function remember(root) {
    const page = pages.get(root);
    if (!page) return;
    page.focused = root.contains(document.activeElement) ? document.activeElement : null;
    // The browser would otherwise scroll the page along with a row that moves.
    document.documentElement.style.overflowAnchor = "none";
    const origin = root.getBoundingClientRect();
    page.before = new Map(moving(root).map(element => {
        const box = element.getBoundingClientRect();
        return [element, { seen: box.top + window.scrollY, top: box.top - origin.top, left: box.left - origin.left, width: box.width }];
    }));
}

export function slide(root, topId) {
    const page = pages.get(root);
    if (!page?.before) return;
    const { before, focused } = page;
    page.before = null;
    requestAnimationFrame(() => requestAnimationFrame(() => document.documentElement.style.overflowAnchor = ""));

    // Moving a row in the document takes the focus from the button inside it.
    if (focused?.isConnected && document.activeElement !== focused && document.activeElement === document.body)
        focused.focus({ preventScroll: true });

    page.slides.forEach(animation => animation.cancel());
    page.slides.clear();
    if (calm.matches) return;

    const easing = token(root, "ease");
    const appear = duration(root, "appear");
    const glide = duration(root, "glide");

    for (const [element, place] of before)
        if (!element.isConnected && element.tagName === "LI") leave(root, element, place, appear, easing);

    // Measured before anything is animated. A part inside another one only slides by what its parent does not cover.
    const now = moving(root).map(element => [element, seenAt(element)]);
    const shifts = new Map();
    for (const [element, top] of now) {
        const parent = element.parentElement.closest("[data-flip]");
        if (!before.has(element)) {
            if (!parent || before.has(parent)) element.animate([{ opacity: 0 }, { opacity: 1 }], { duration: appear, easing });
            continue;
        }

        const shift = before.get(element).seen - top;
        shifts.set(element, shift);
        const distance = shift - (shifts.get(parent) ?? 0);
        if (Math.abs(distance) < 0.5) continue;
        const animation = element.animate([{ transform: `translateY(${distance}px)` }, { transform: "none" }], { duration: glide, easing });
        page.slides.set(element, animation);
        // The model that was moved passes in front of the others.
        if (topId && element.dataset.cardId === topId) element.style.zIndex = "1";
        const settle = () => {
            if (page.slides.get(element) === animation) page.slides.delete(element);
            element.style.zIndex = "";
        };
        animation.onfinish = settle;
        animation.oncancel = settle;
    }
}

// The removed row is no longer part of the page, so a copy of it fades in its old place, behind the others.
function leave(root, element, place, appear, easing) {
    const copy = element.cloneNode(true);
    for (const part of [copy, ...copy.querySelectorAll("*")])
        for (const name of ["id", "data-flip", "data-focus", "data-card-id"]) part.removeAttribute(name);
    copy.inert = true;
    copy.setAttribute("aria-hidden", "true");
    Object.assign(copy.style, {
        position: "absolute", zIndex: "-1", pointerEvents: "none", listStyle: "none",
        top: `${place.top}px`, left: `${place.left}px`, width: `${place.width}px`
    });
    root.append(copy);
    copy.animate([{ opacity: 1 }, { opacity: 0 }], { duration: appear, easing, fill: "forwards" })
        .finished.finally(() => copy.remove());
}

// Scrolls only as far as needed, and once more when the part around the target has unfolded.
export function focus(root, id, scrollsIntoView) {
    const target = find(root, id);
    if (!target) return;
    target.focus({ preventScroll: true });
    if (!scrollsIntoView) return;
    const area = target.closest("form, li") ?? target;
    const shown = area.matches(".fm-provider") || area.matches(".fm-settings") ? target.closest("[data-focus-area]") ?? target : area;
    shown.scrollIntoView({ block: "nearest" });
    setTimeout(() => { if (shown.contains(document.activeElement)) shown.scrollIntoView({ block: "nearest" }); },
        duration(root, "open") + 20);
}
