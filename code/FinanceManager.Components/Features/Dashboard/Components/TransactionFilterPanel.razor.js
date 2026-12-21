// The desktop panel must follow the sticky bar without intercepting clicks in the list.
// The phone uses a modal dialog for native focus trapping and background inertness.
const panels = new Map();
const triggerSelector = '[data-testid="transactions-filter-button"]';

export function open(dialog, anchor, mobile, reference) {
    close(dialog.id, false);
    const controller = new AbortController();
    const options = { signal: controller.signal };
    const heading = dialog.querySelector("h2");
    const appBar = document.querySelector(".mud-appbar");
    const layout = anchor.closest(".fm-tx-layout") ?? anchor;
    let observer;
    let previousOverflow;

    const place = () => {
        const bar = anchor.getBoundingClientRect();
        const right = Math.min(layout.getBoundingClientRect().right, document.documentElement.clientWidth - 8);
        const beside = bar.right + 12;
        const width = Math.min(Math.max(300, right - beside), 392, right - 8);
        const left = Math.max(8, right - width);
        const topLimit = Math.max(8, appBar?.getBoundingClientRect().bottom ?? 0);
        dialog.style.width = `${width}px`;
        dialog.style.left = `${left}px`;
        const top = Math.max(topLimit, Math.min(bar.top - 8, window.innerHeight - 388));
        dialog.style.top = `${top}px`;
        dialog.style.setProperty("--filter-max-height", `${window.innerHeight - top - 8}px`);
    };

    const dismiss = async (restoreFocus = true) => {
        close(dialog.id, restoreFocus);
        try {
            await reference.invokeMethodAsync("CloseFromBrowserAsync");
        } catch {
            // The component can be disposed when an outside click navigates.
        }
    };

    const dismissOnEscape = event => {
        if (event.key !== "Escape" || event.defaultPrevented) return;
        event.preventDefault();
        void dismiss();
    };

    if (mobile) {
        dialog.style.removeProperty("width");
        dialog.style.removeProperty("left");
        dialog.style.removeProperty("top");
        dialog.style.removeProperty("--filter-max-height");
        previousOverflow = document.body.style.overflow;
        document.body.style.overflow = "hidden";
        dialog.showModal();
        dialog.addEventListener("keydown", dismissOnEscape, options);
        dialog.addEventListener("cancel", event => {
            event.preventDefault();
            void dismiss();
        }, options);
        dialog.addEventListener("click", event => {
            if (event.target === dialog) void dismiss();
        }, options);
    } else {
        dialog.show();
        place();
        observer = new ResizeObserver(place);
        observer.observe(dialog);
        observer.observe(layout);
        window.addEventListener("scroll", place, { ...options, passive: true });
        window.addEventListener("resize", place, options);
        document.addEventListener("click", event => {
            if (!dialog.contains(event.target) && !anchor.querySelector(triggerSelector)?.contains(event.target))
                void dismiss(!event.target.closest("button, a[href], input, select, textarea, [tabindex]"));
        }, { ...options, capture: true });
        document.addEventListener("keydown", dismissOnEscape, options);
    }

    dialog.addEventListener("input", event => {
        if (!event.target.matches("input[type=search]")) return;
        if (!event.target.value.trim()) dialog.style.removeProperty("--filter-search-height");
        else if (!dialog.style.getPropertyValue("--filter-search-height"))
            dialog.style.setProperty("--filter-search-height", getComputedStyle(dialog).height);
    }, options);
    dialog.addEventListener("click", event => {
        if (event.target.closest('[data-testid="transactions-label-clear"]'))
            dialog.style.removeProperty("--filter-search-height");
    }, options);

    panels.set(dialog.id, { dialog, anchor, controller, observer, previousOverflow });
    heading.focus({ preventScroll: true });
}

export function close(id, restoreFocus = true) {
    const panel = panels.get(id);
    if (!panel) return;

    panel.controller.abort();
    panel.observer?.disconnect();
    panels.delete(id);
    if (panel.previousOverflow !== undefined) document.body.style.overflow = panel.previousOverflow;
    panel.dialog.close();
    if (restoreFocus) panel.anchor.querySelector(triggerSelector)?.focus({ preventScroll: true });
    panel.dialog.style.removeProperty("--filter-search-height");
}
