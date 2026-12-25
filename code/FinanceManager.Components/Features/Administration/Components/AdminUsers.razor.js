// What the Users page cannot do from .NET: decide what a repeated click means, keep the page behind an open person out of
// reach, move the focus, let the card glide to its new height.
// data-spot names what can get the focus, data-guard marks buttons after which the page changes under the pointer.
const beside = matchMedia("(min-width: 1280px)");
const calm = matchMedia("(prefers-reduced-motion: reduce)");
const reach = 8;

export function attach(root, page) {
    const stop = new AbortController();
    const signal = stop.signal;
    const list = root.querySelector(".fm-users-list");
    const panel = root.querySelector(".fm-users-panel");
    const isOpen = () => panel.classList.contains("fm-users-panel--open");
    const token = name => getComputedStyle(root).getPropertyValue(`--fm-${name}`).trim();
    const spot = name => name && [...root.querySelectorAll("[data-spot]")].find(element => element.dataset.spot === name);

    let last = null;        // the click that may be repeated
    let isKeyboard = false; // whether the last press came from the keyboard
    let height = 0;         // of the card, as it was last drawn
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
        last = !button || isKeyboard ? null : {
            x: event.clientX, y: event.clientY, at: performance.now(),
            // Opening beside the list and closing leave the rest of the page in use.
            time: Number(button.dataset.guard) || (button.classList.contains("fm-users-row") && beside.matches ? 500 : 1500),
            isConfirm: "confirm" in button.dataset
        };
    }, { capture: true, signal });

    document.addEventListener("keydown", event => {
        last = null;
        // A held Enter must not run on into the button that gets the focus next.
        if (event.repeat && event.key === "Enter") event.preventDefault();
        if (event.key === "Enter") isKeyboard = true;
        if (/^Arrow(Up|Down)$/.test(event.key) && event.target.matches?.(".fm-users-row, .fm-users-search input")) {
            // Without scrolling the page, and the focus stays in the list.
            event.preventDefault();
            isKeyboard = false;
        }
        // The status bar answers its own Escape. An open dialog or account menu closes first.
        if (event.key !== "Escape" || event.target.closest?.(".fm-status") || document.querySelector(".mud-dialog, .fm-menu-drawer [aria-expanded=true]")) return;
        const from = [["[data-spot=password-form]", "password"], [".fm-users-search", "search"]]
            .find(([area]) => event.target.closest?.(area))?.[1];
        if (from === "search") event.preventDefault();
        isKeyboard = true;
        page.invokeMethodAsync("OnEscapeAsync", from ?? "");
    }, { capture: true, signal });

    // ---- Under 1280 px the person covers the page, so nothing behind can be reached. The app bar and the menus are hidden in app.css.
    const cover = () => {
        const covers = isOpen() && !beside.matches;
        list.inert = covers;
        if (covers) panel.setAttribute("role", "dialog");
        else panel.removeAttribute("role");
    };
    beside.addEventListener("change", cover, { signal });

    const seen = new ResizeObserver(() => height = panel.offsetHeight);
    seen.observe(panel);

    // Going back must not scroll the list to where it was when the person was opened.
    history.scrollRestoration = "manual";

    const focus = (name, scrolls = false) => {
        // The search or the filter can hide the row the focus belongs to.
        const isHidden = name?.startsWith("user-") && !spot(name);
        const target = spot(isHidden ? "search" : name);
        const control = target?.matches("div, form") ? target.querySelector("button, input") : target;
        control?.focus({ preventScroll: !scrolls || isHidden });
    };

    return {
        // Another person is open, or nobody.
        placed(userId, previousId, next) {
            const wasInside = panel.contains(document.activeElement);
            cover();
            if (userId !== null) {
                const person = panel.querySelector(".fm-user");
                panel.querySelector(".fm-users-person").scrollTop = 0;
                if (previousId !== null && !calm.matches) {
                    const easing = token("ease");
                    person.animate([{ opacity: .45 }, { opacity: 1 }], { duration: parseFloat(token("motion-appear")), easing });
                    glide?.cancel();
                    // From the height it has at this moment, also in the middle of a change.
                    const from = height, to = panel.offsetHeight;
                    if (beside.matches && from !== to) {
                        panel.classList.add("fm-users-panel--sizing");
                        glide = panel.animate([{ height: `${from}px` }, { height: `${to}px` }], { duration: parseFloat(token("motion-glide")), easing });
                        glide.onfinish = () => panel.classList.remove("fm-users-panel--sizing");
                    }
                }
                if (isKeyboard || wasInside || !beside.matches) focus("person");
            } else if (previousId !== null && (wasInside || isKeyboard || !beside.matches || next)) {
                focus(next ?? `user-${previousId}`, Boolean(next));
            }
        },
        // A change was saved, or not; null when it was about somebody whose card is no longer open.
        settle(isSaved, focusSpot) {
            // After a failure the same button works again at once. Only the button of a closed question is gone, so the second
            // half of a double click would hit what lies below.
            if (last && isSaved) last.at = performance.now();
            else if (last && isSaved === false) last = last.isConfirm ? { ...last, time: 500 } : null;
            if (focusSpot) focus(focusSpot, true);
        },
        focus: (name, scrolls = true) => focus(name, scrolls),
        // Once more when the form has unfolded.
        focusForm() {
            const form = spot("password-form");
            const show = () => form?.scrollIntoView({ block: "nearest" });
            form?.querySelector("input").focus({ preventScroll: true });
            show();
            setTimeout(() => { if (form?.contains(document.activeElement)) show(); }, parseFloat(token("motion-open")) + 20);
        },
        detach() {
            stop.abort();
            seen.disconnect();
            history.scrollRestoration = "auto";
        }
    };
}
