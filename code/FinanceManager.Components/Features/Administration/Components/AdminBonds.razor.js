// What the Bonds page cannot do from .NET: move the focus, keep the page behind an open card out of reach, and scroll inside
// the card only as far as needed. data-spot names what can get the focus, data-reveal what is shown together with it.
const beside = matchMedia("(min-width: 1280px)");

export function attach(root, page) {
    const stop = new AbortController();
    const signal = stop.signal;
    const list = root.querySelector(".fm-bonds-list");
    const panel = root.querySelector(".fm-bonds-panel");
    const isOpen = () => panel.classList.contains("fm-bonds-panel--open");
    const spot = name => name && [...root.querySelectorAll("[data-spot]")].find(element => element.dataset.spot === name);

    let typed = null; // the spot of the field used last

    panel.addEventListener("focusin", event => {
        if (event.target.matches("input, select")) typed = event.target.dataset.spot;
    }, { signal });

    document.addEventListener("keydown", event => {
        // A held Enter must not run on into the button that gets the focus next.
        if (event.repeat && event.key === "Enter") event.preventDefault();
        // An open dialog or account menu comes first.
        if (document.querySelector(".mud-dialog, .fm-menu-drawer [aria-expanded=true]")) return;

        const search = spot("search");
        if (event.key === "Escape" && event.target.closest?.(".fm-status")) return; // The status bar answers its own.
        if (event.key === "Escape" && isOpen()) {
            event.preventDefault();
            page.invokeMethodAsync("OnEscapeAsync");
        } else if (event.key === "/" && !isOpen() && !event.target.matches("input, select, textarea")) {
            event.preventDefault();
            search.focus();
        } else if (/^Arrow(Up|Down)$/.test(event.key) && event.target.matches(".fm-bonds-list [data-spot=search], button.fm-bonds-row")) {
            event.preventDefault();
            const rows = [...list.querySelectorAll("button.fm-bonds-row")];
            const place = rows.indexOf(event.target);
            if (event.key === "ArrowUp" && place <= 0) search.focus();
            else rows[Math.min(rows.length - 1, place + (event.key === "ArrowDown" ? 1 : -1))]?.focus();
        }
    }, { capture: true, signal });

    // Under 1280 px the card covers the page, so nothing behind it can be reached. The app bar and the menus are hidden in app.css.
    const cover = () => {
        const covers = isOpen() && !beside.matches;
        list.inert = covers;
        if (covers) panel.setAttribute("role", "dialog");
        else panel.removeAttribute("role");
    };
    beside.addEventListener("change", cover, { signal });

    // Going back must not scroll the list to where it was when the card was opened.
    history.scrollRestoration = "manual";

    // Only the inside of the card scrolls, and only when the element is not in view.
    const reveal = element => {
        const box = panel.querySelector("[data-scroll]");
        const target = element.closest("[data-reveal]") ?? element;
        if (!box?.contains(target)) return;
        const gap = 4, area = box.getBoundingClientRect(), own = target.getBoundingClientRect();
        if (own.bottom > area.bottom - gap) box.scrollTop += own.bottom - area.bottom + gap;
        else if (own.top < area.top + gap) box.scrollTop -= area.top - own.top + gap;
    };

    const focus = name => {
        const target = spot(name);
        if (!target) return;
        target.focus({ preventScroll: true });
        if (target.matches("input:not([type=date])")) target.select();
        if (name === "title") panel.querySelector("[data-scroll]").scrollTop = 0;
        else reveal(target);
    };

    return {
        placed(isOpen, next) {
            cover();
            typed = null;
            // The search can hide the row the focus belongs to.
            if (!isOpen) (spot(next) ?? spot("search"))?.focus({ preventScroll: true });
        },
        focus,
        // After a change that was not saved: back to the field it was typed into.
        restore: () => focus(spot(typed) ? typed : "title"),
        detach() {
            stop.abort();
            history.scrollRestoration = "auto";
        }
    };
}
