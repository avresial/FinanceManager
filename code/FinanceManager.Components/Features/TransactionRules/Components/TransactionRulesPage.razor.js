// What the Transaction rules page cannot do from .NET: move the focus, let the arrow keys walk along the list, keep the page
// behind an open card out of reach, and scroll inside the card only as far as needed.
// data-spot names what can get the focus, data-reveal what is shown together with it.
const beside = matchMedia("(min-width: 1280px)");

export function attach(root, page) {
    const stop = new AbortController();
    const signal = stop.signal;
    const list = root.querySelector(".fm-rules-list");
    const card = root.querySelector(".fm-rules-card");
    const isOpen = () => card.classList.contains("fm-rules-card--open");
    // Some buttons exist twice, for wide and for small screens; the hidden one cannot get the focus.
    const spot = name => name && [...document.querySelectorAll("[data-spot]")]
        .find(element => element.dataset.spot === name && element.getClientRects().length > 0);

    let typed = null; // the spot of the field used last

    card.addEventListener("focusin", event => {
        if (event.target.matches("input, select")) typed = event.target.dataset.spot;
    }, { signal });

    let isTaken = false; // whether the key belongs to an open dialog or menu, which can be gone before the key gets here
    document.addEventListener("keydown", event => {
        isTaken = !!document.querySelector(".mud-dialog, .fm-menu-drawer [aria-expanded=true]");
        // A held Enter must not run on into the button that gets the focus next.
        if (event.repeat && event.key === "Enter") event.preventDefault();
    }, { capture: true, signal });

    // Not captured, so an open list of labels can keep Escape for itself.
    document.addEventListener("keydown", event => {
        if (event.defaultPrevented || isTaken) return;
        if (event.key === "Escape" && isOpen() && !event.target.closest?.(".fm-status")) {
            event.preventDefault();
            page.invokeMethodAsync("OnEscapeAsync");
        } else if (/^Arrow(Up|Down)$/.test(event.key) && event.target.matches(".rule-open")) {
            event.preventDefault();
            const rows = [...list.querySelectorAll(".rule-open")];
            rows[rows.indexOf(event.target) + (event.key === "ArrowUp" ? -1 : 1)]?.focus();
        }
    }, { signal });

    // Under 1280 px the card covers the page, so nothing behind it can be reached. app.css hides the app bar and the menus.
    const cover = () => {
        const covers = isOpen() && !beside.matches;
        list.inert = covers;
        if (covers) card.setAttribute("role", "dialog");
        else card.removeAttribute("role");
    };
    beside.addEventListener("change", cover, { signal });

    // Going back must not scroll the list to where it was when the card was opened.
    history.scrollRestoration = "manual";

    // Only the inside of the card scrolls, and only when the element is not in view.
    const reveal = element => {
        const box = card.querySelector("[data-scroll]");
        const target = element.closest("[data-reveal]") ?? element;
        if (!box?.contains(target)) return;
        const gap = 8, area = box.getBoundingClientRect(), own = target.getBoundingClientRect();
        if (own.bottom > area.bottom - gap) box.scrollTop += own.bottom - area.bottom + gap;
        else if (own.top < area.top + gap) box.scrollTop -= area.top - own.top + gap;
    };

    const focus = name => {
        const target = spot(name);
        target?.focus({ preventScroll: true });
        if (target) reveal(target);
    };

    return {
        // The card is open, or closed again. The named place gets the focus.
        placed(isShown, name, isElsewhere) {
            cover();
            typed = null;
            const target = spot(name) ?? spot("new") ?? list.querySelector("button");
            target?.focus({ preventScroll: true });
            // A new rule can be at the end of a long list. Otherwise the list stays where it is.
            if (isElsewhere) target?.scrollIntoView({ block: "nearest", behavior: "instant" });
        },
        focus,
        // The first of these that is in use: at the end of the list one of the arrows is not.
        focusFirst: (...names) => names.map(spot).find(element => element && !element.disabled)?.focus({ preventScroll: true }),
        // What was asked for appears below everything else, so it goes to the top as far as there is room.
        reveal(name) {
            const box = card.querySelector("[data-scroll]"), target = spot(name);
            if (box && target) box.scrollTop += target.getBoundingClientRect().top - box.getBoundingClientRect().top;
        },
        // After a change that was not given up: back to the field it was typed into.
        restore: () => focus(spot(typed) ? typed : "title"),
        detach() {
            stop.abort();
            history.scrollRestoration = "auto";
        }
    };
}
