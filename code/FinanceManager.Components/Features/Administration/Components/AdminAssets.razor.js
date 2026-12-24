// What the Assets page cannot do from .NET: move along the list with the arrow keys without scrolling the page, keep the
// page behind a covering card out of reach, and give the focus back when the card closes.
const beside = matchMedia("(min-width: 1280px)");

export function attach(root) {
    const stop = new AbortController();
    const signal = stop.signal;
    const outside = [root.querySelector(".asset-register"), ...document.querySelectorAll(".mud-appbar, .mud-drawer")];
    const search = () => root.querySelector(".asset-toolbar input");
    let isOpen = false;
    let opener = null;

    const cover = () => { for (const element of outside) element.inert = isOpen && !beside.matches; };
    beside.addEventListener("change", cover, { signal });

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
            for (const element of outside) element.inert = false;
        }
    };
}
