export function attach(root, page) {
    const stop = new AbortController();
    const options = { signal: stop.signal };
    const list = root.querySelector(".fm-logs-list");
    const panel = root.querySelector(".fm-logs-panel");
    const beside = matchMedia("(min-width: 1280px)");
    const covering = matchMedia("(max-width: 1279.98px)"); // the query the covering styles use
    const outside = [...document.querySelectorAll(".mud-appbar, .mud-drawer, .fm-bottom-nav, .fm-user-popover")];
    const inertBefore = new Map();
    let trigger = null;
    let selected = null;
    let firstRow = null;
    let autoOpen = false;
    let loadControl = null;

    function cover(covers) {
        for (const element of [list, ...outside]) {
            if (covers && !inertBefore.has(element)) {
                inertBefore.set(element, element.inert);
                element.inert = true;
            } else if (!covers && inertBefore.has(element)) {
                element.inert = inertBefore.get(element);
                inertBefore.delete(element);
            }
        }
        if (covers) {
            panel.setAttribute("role", "dialog");
            panel.setAttribute("aria-modal", "true");
        } else {
            panel.removeAttribute("role");
            panel.removeAttribute("aria-modal");
        }
    }

    function sync() {
        const open = panel.dataset.open === "true";
        const active = list.querySelector('[data-log-row][aria-pressed="true"]');
        const covers = open && covering.matches;
        cover(covers);
        if (active && active !== selected) {
            panel.scrollTop = 0;
            if (!autoOpen || covers) panel.querySelector("[data-log-heading]")?.focus({ preventScroll: true });
            autoOpen = false;
        } else if (!open && selected) {
            if (panel.contains(document.activeElement) || document.activeElement === document.body) {
                const target = trigger?.isConnected ? trigger : selected;
                target.focus({ preventScroll: true });
            }
        }
        selected = active;

        const first = list.querySelector("[data-log-row]");
        if (first && first !== firstRow && !open && beside.matches) {
            autoOpen = true;
            panel.setAttribute("data-instant", "");
            first.click();
        }
        firstRow = first;

        if (loadControl && !list.querySelector('[aria-disabled="true"].fm-logs-filter')) {
            if (document.activeElement === document.body) {
                const target = loadControl.isConnected && !loadControl.disabled
                    ? loadControl
                    : list.querySelector('.fm-logs-filter[aria-pressed="true"]');
                target?.focus({ preventScroll: true });
            }
            loadControl = null;
        }
    }

    list.addEventListener("click", event => {
        const row = event.target.closest("[data-log-row]");
        if (row && !autoOpen) {
            trigger = row;
            panel.removeAttribute("data-instant");
        }
        const load = event.target.closest("[data-log-load]");
        if (load) loadControl = load;
    }, options);

    panel.addEventListener("click", event => {
        if (event.target.closest(".fm-log-close, .fm-log-back")) panel.removeAttribute("data-instant");
    }, options);

    document.addEventListener("keydown", event => {
        if (panel.dataset.open === "true" && event.key === "Escape"
            && !document.querySelector(".mud-dialog, .fm-menu-drawer [aria-expanded=true]")) {
            event.preventDefault();
            panel.removeAttribute("data-instant");
            page.invokeMethodAsync("CloseFromKeyboardAsync");
        }
        if (event.repeat && event.key === "Enter" && root.contains(event.target)) event.preventDefault();

        const row = event.target.closest?.("[data-log-row]");
        if (!row || !["ArrowUp", "ArrowDown"].includes(event.key)) return;

        event.preventDefault();
        const adjacent = event.key === "ArrowUp" ? row.previousElementSibling : row.nextElementSibling;
        if (adjacent?.matches("[data-log-row]")) adjacent.focus();
    }, { capture: true, signal: stop.signal });

    beside.addEventListener("change", () => {
        sync();
        if (!beside.matches && selected && !panel.contains(document.activeElement))
            panel.querySelector("[data-log-heading]")?.focus({ preventScroll: true });
    }, options);

    covering.addEventListener("change", sync, options);

    const observer = new MutationObserver(sync);
    observer.observe(list, { childList: true, subtree: true, attributeFilter: ["aria-pressed", "aria-disabled"] });
    observer.observe(panel, { attributeFilter: ["data-open"] });
    sync();

    return {
        dispose() {
            stop.abort();
            observer.disconnect();
            cover(false);
        }
    };
}
