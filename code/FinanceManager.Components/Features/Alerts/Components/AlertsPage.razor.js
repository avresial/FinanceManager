// What the Alerts page cannot do from .NET: decide what a repeated click means, keep the page behind an open alert out of reach,
// move the focus, let the arrow keys walk along the list, and let the card glide to its new height.
// data-spot names what can get the focus, data-guard marks buttons after which the page changes under the pointer.
const beside = matchMedia("(min-width: 1280px)");
const sheet = matchMedia("(max-width: 959.98px)");
const calm = matchMedia("(prefers-reduced-motion: reduce)");
const reach = 8;

export function attach(root, page) {
    const stop = new AbortController();
    const signal = stop.signal;
    const list = root.querySelector(".fm-alerts-list");
    const card = root.querySelector(".fm-alerts-card");
    const isOpen = () => card.classList.contains("fm-alerts-card--open");
    const token = name => getComputedStyle(root).getPropertyValue(`--fm-${name}`).trim();
    // Some buttons exist twice, for wide and for small screens; the hidden one cannot get the focus.
    const spot = name => name && [...document.querySelectorAll("[data-spot]")]
        .find(element => element.dataset.spot === name && element.getClientRects().length > 0);

    let last = null;          // the click that may be repeated
    let isKeyboard = false;   // whether the last press came from the keyboard
    let isFollowing = false;  // whether the card only goes along with the arrow keys
    let height = 0;           // of the card, as it was last drawn
    let glide = null;

    // ---- A second click in the same place never reaches what has moved under the pointer in the meantime.
    const isRepeat = event => last && event.detail > 0 && performance.now() - last.at <= last.time
        && Math.hypot(event.clientX - last.x, event.clientY - last.y) <= reach;
    // Pressing down already moves the focus.
    document.addEventListener("mousedown", event => { if (isRepeat(event)) event.preventDefault(); }, { capture: true, signal });
    document.addEventListener("click", event => {
        isKeyboard = event.detail === 0;
        if (isRepeat(event)) {
            event.preventDefault();
            event.stopImmediatePropagation();
            last.at = performance.now();
            return;
        }

        const button = event.target.closest("[data-guard]");
        last = !button || isKeyboard ? null
            : { x: event.clientX, y: event.clientY, at: performance.now(), time: Number(button.dataset.guard) || 700 };
    }, { capture: true, signal });

    // ---- The arrow keys walk along the list, and an open card goes along. A held key only moves; the card follows its release.
    const follow = row => {
        if (!isOpen() || row.getAttribute("aria-expanded") === "true" || card.querySelector("form")) return;
        isFollowing = true;
        row.click();
    };
    document.addEventListener("keydown", event => {
        last = null;
        // A held Enter must not run on into the button that gets the focus next.
        if (event.repeat && event.key === "Enter") event.preventDefault();
        if (event.key === "Enter") isKeyboard = true;

        const row = event.target.closest?.(".fm-alert-open");
        if (row && (event.key === "ArrowUp" || event.key === "ArrowDown")) {
            event.preventDefault();
            const rows = [...list.querySelectorAll(".fm-alert-open")];
            const next = rows[rows.indexOf(row) + (event.key === "ArrowUp" ? -1 : 1)];
            next?.focus();
            if (next && !event.repeat) follow(next);
        }

        if (event.key !== "Escape" || !isOpen() || document.querySelector(".mud-dialog")) return;
        isKeyboard = true;
        page.invokeMethodAsync("OnEscapeAsync");
    }, { capture: true, signal });
    document.addEventListener("keyup", event => {
        const row = event.target.closest?.(".fm-alert-open");
        if (row && (event.key === "ArrowUp" || event.key === "ArrowDown")) follow(row);
    }, { signal });

    // ---- Under 1280 px the alert covers the page, so nothing behind it can be reached. app.css hides the bars where it covers
    // them; behind the sheet of a phone they stay in view.
    const outside = () => document.querySelectorAll(".mud-appbar, .mud-drawer, .fm-bottom-nav");
    const cover = () => {
        const covers = isOpen() && !beside.matches;
        list.inert = covers;
        for (const bar of outside()) bar.inert = isOpen() && sheet.matches;
        if (covers) card.setAttribute("role", "dialog");
        else card.removeAttribute("role");
    };
    for (const width of [beside, sheet]) width.addEventListener("change", cover, { signal });

    const seen = new ResizeObserver(() => height = card.offsetHeight);
    seen.observe(card);

    // Going back must not scroll the list to where it was when the alert was opened.
    history.scrollRestoration = "manual";

    const focus = (name, scrolls = false) => spot(name)?.focus({ preventScroll: !scrolls });

    // The content of the card is another one: it fades in, and the card glides to the height it needs now.
    const swap = () => {
        const body = card.querySelector(".fm-alert-body");
        if (body) body.scrollTop = 0;
        glide?.cancel();
        if (calm.matches) return;
        const easing = token("ease");
        body?.animate([{ opacity: .45 }, { opacity: 1 }], { duration: parseFloat(token("motion-appear")), easing });
        // From the height it has at this moment, also in the middle of a change.
        const from = height, to = card.offsetHeight;
        if (from === to || !beside.matches && !sheet.matches) return;
        card.classList.add("fm-alerts-card--sizing");
        const animation = card.animate([{ height: `${from}px` }, { height: `${to}px` }], { duration: parseFloat(token("motion-glide")), easing });
        glide = animation;
        animation.onfinish = animation.oncancel = () => { if (glide === animation) card.classList.remove("fm-alerts-card--sizing"); };
    };

    return {
        // Another alert is open, or none. target gets the focus in the card, back when the card is closed.
        placed(isShown, wasShown, target, back) {
            const wasInside = card.contains(document.activeElement) || document.activeElement === document.body;
            const follows = isFollowing;
            isFollowing = false;
            cover();
            if (isShown) {
                if (wasShown) swap();
                else {
                    const body = card.querySelector(".fm-alert-body");
                    if (body) body.scrollTop = 0;
                }
                if (!follows && (target !== "heading" || isKeyboard || wasShown && wasInside || !beside.matches)) focus(target);
            } else if (wasShown && (wasInside || isKeyboard || !beside.matches)) focus(back);
        },
        // The open alert changed between reading and editing.
        swapped(target) {
            // The answer of the server can come late, and the second half of a double click later still.
            if (last) last.at = performance.now();
            swap();
            focus(target);
        },
        focus: name => focus(name, true),
        // After all matching transactions were asked for from the keyboard: on to the first new one.
        focusIfKeyboard(name) { if (isKeyboard) focus(name, true); },
        detach() {
            stop.abort();
            seen.disconnect();
            for (const bar of outside()) bar.inert = false;
            history.scrollRestoration = "auto";
        }
    };
}
