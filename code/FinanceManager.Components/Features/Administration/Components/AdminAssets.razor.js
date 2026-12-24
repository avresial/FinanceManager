// What the Assets page cannot do from .NET: move along the list with the arrow keys without scrolling the page, keep the
// page behind a covering card out of reach, give the focus back when the card closes, and keep it in the card while the
// card disables or replaces the control that was used.
const beside = matchMedia("(min-width: 1280px)");

export function attach(root) {
    const stop = new AbortController();
    const signal = stop.signal;
    const outside = [root.querySelector(".asset-register"), ...document.querySelectorAll(".mud-appbar, .mud-drawer")];
    const search = () => root.querySelector(".asset-toolbar input");
    let isOpen = false;
    let opener = null;
    let used = null;
    let isSubmitted = false;

    const cover = () => { for (const element of outside) element.inert = isOpen && !beside.matches; };
    beside.addEventListener("change", cover, { signal });

    const focusInvalid = () => {
        const field = root.querySelector(".asset-panel [aria-invalid=true]");
        if (!field) return false;
        const more = field.closest("details");
        if (more) more.open = true;
        field.focus();
        return true;
    };
    root.addEventListener("submit", () => { isSubmitted = !focusInvalid(); }, { signal });
    root.addEventListener("focusin", event => { if (event.target.closest(".asset-panel")) used = event.target; }, { signal });

    const keep = new MutationObserver(() => {
        const content = root.querySelector(".asset-content");
        if (!isOpen || !content || content.firstElementChild?.querySelector(":scope > fieldset:disabled") || document.querySelector(".mud-dialog")) return;
        if (isSubmitted && focusInvalid()) {
            isSubmitted = false;
            return;
        }
        if (document.activeElement !== document.body) return;
        if (used?.isConnected) used.focus({ preventScroll: true });
        if (document.activeElement === document.body) content.querySelector("h2")?.focus({ preventScroll: true });
    });
    keep.observe(root, { childList: true, subtree: true, attributes: true, attributeFilter: ["disabled", "aria-invalid"] });

    document.addEventListener("keydown", event => {
        if (document.querySelector(".mud-dialog") || event.ctrlKey || event.metaKey || event.altKey) return;
        if (event.key === "/" && !event.target.closest("input, select, textarea")) {
            event.preventDefault();
            search().focus();
            return;
        }
        const rows = [...root.querySelectorAll(".asset-row")];
        const at = rows.indexOf(event.target);
        if (!/^Arrow(Up|Down)$/.test(event.key) || at < 0 && event.target !== search()) return;
        event.preventDefault();
        if (event.key === "ArrowDown") rows[Math.min(at + 1, rows.length - 1)]?.focus();
        else if (at >= 0) (rows[at - 1] ?? search()).focus();
    }, { signal });

    return {
        // Another card is open, or none.
        placed(open) {
            isOpen = open;
            used = null;
            cover();
            if (open) {
                opener = root.querySelector(".asset-row[aria-current=true]") ?? root.querySelector(".asset-toolbar .asset-primary");
                root.querySelector(".asset-add input")?.focus({ preventScroll: true });
            } else {
                (opener?.isConnected ? opener : search()).focus({ preventScroll: true });
            }
        },
        detach() {
            stop.abort();
            keep.disconnect();
            for (const element of outside) element.inert = false;
        }
    };
}
