// What the Users page cannot do from .NET: decide what a repeated click means, keep the page behind an open person out of
// reach, move the focus, let the card glide to its new height, and place the message where it covers nothing in use.
// data-spot names what can get the focus, data-guard marks buttons after which the page changes under the pointer.
const beside = matchMedia("(min-width: 1280px)");
const calm = matchMedia("(prefers-reduced-motion: reduce)");
const reach = 8;

export function attach(root, page) {
    const stop = new AbortController();
    const signal = stop.signal;
    const list = root.querySelector(".fm-users-list");
    const panel = root.querySelector(".fm-users-panel");
    const outside = [...document.querySelectorAll(".mud-appbar, .mud-drawer")];
    const isOpen = () => panel.classList.contains("fm-users-panel--open");
    const token = name => getComputedStyle(root).getPropertyValue(`--fm-${name}`).trim();
    const spot = name => name && [...root.querySelectorAll("[data-spot]")].find(element => element.dataset.spot === name);

    let last = null;        // the click that may be repeated
    let isKeyboard = false; // whether the last press came from the keyboard
    let used = null;        // the spot the message must not cover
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
        if (event.key !== "Escape" || document.querySelector(".mud-dialog")) return;
        const from = [["[data-message]", "message"], ["[data-spot=password-form]", "password"], [".fm-users-search", "search"]]
            .find(([area]) => event.target.closest?.(area))?.[1];
        if (from === "search") event.preventDefault();
        isKeyboard = true;
        page.invokeMethodAsync("OnEscapeAsync", from ?? "");
    }, { capture: true, signal });

    // ---- Under 1280 px the person covers the page, so nothing behind can be reached.
    const cover = () => {
        const covers = isOpen() && !beside.matches;
        for (const element of [list, ...outside]) element.inert = covers;
        if (covers) panel.setAttribute("role", "dialog");
        else panel.removeAttribute("role");
    };
    beside.addEventListener("change", () => { cover(); place(); }, { signal });
    addEventListener("resize", () => place(), { signal });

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

    // ---- The message starts at the bottom and goes above or below what it would cover: always the part just used, and
    // the gift codes when there is room.
    const place = () => {
        const message = root.querySelector("[data-message]");
        if (!message) return;
        message.style.bottom = "";
        const gap = 8;
        const own = message.getBoundingClientRect();
        const box = element => element?.getBoundingClientRect();
        const inUse = [box(spot(used))].filter(area => area?.height);
        const gifts = isOpen() ? [...panel.querySelectorAll(".fm-user-gift")].map(box) : [];
        const tops = [own.top, ...[...inUse, ...gifts].flatMap(area => [area.top - gap - own.height, area.bottom + gap])]
            .filter(top => top >= gap && top + own.height <= innerHeight - gap);
        const free = areas => tops.find(top => areas.every(area =>
            area.bottom <= top || area.top >= top + own.height || area.right <= own.left || area.left >= own.right));
        const top = free([...inUse, ...gifts]) ?? free(inUse) ?? own.top;
        if (top !== own.top) message.style.bottom = `${innerHeight - top - own.height}px`;
    };

    return {
        // Another person is open, or nobody.
        placed(userId, previousId, next) {
            const wasInside = panel.contains(document.activeElement);
            cover();
            // The message can stay, but what it was about is gone.
            used = next;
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
            place();
        },
        // A change was saved, or not; null when it was about somebody whose card is no longer open.
        settle(isSaved, usedSpot, focusSpot) {
            // After a failure the same button works again at once. Only the button of a closed question is gone, so the second
            // half of a double click would hit what lies below.
            if (last && isSaved) last.at = performance.now();
            else if (last && isSaved === false) last = last.isConfirm ? { ...last, time: 500 } : null;
            used = usedSpot;
            if (focusSpot) focus(focusSpot, true);
            place();
        },
        focus: (name, scrolls = true) => focus(name, scrolls),
        // Once more when the form has unfolded.
        focusForm() {
            const form = spot("password-form");
            const show = () => form?.scrollIntoView({ block: "nearest" });
            form?.querySelector("input").focus({ preventScroll: true });
            show();
            place();
            setTimeout(() => { if (form?.contains(document.activeElement)) { show(); place(); } }, parseFloat(token("motion-open")) + 20);
        },
        detach() {
            stop.abort();
            seen.disconnect();
            for (const element of outside) element.inert = false;
            history.scrollRestoration = "auto";
        }
    };
}
