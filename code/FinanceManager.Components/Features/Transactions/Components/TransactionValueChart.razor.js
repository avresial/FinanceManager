// Turns the pointer into a day. .NET hears only about a new day, at most once per frame and never while it is still drawing the last one.
const keys = new Set(["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "PageUp", "PageDown", "Home", "End", "Escape"]);

export function attach(chart, reference) {
    const stop = new AbortController();
    const options = { signal: stop.signal };
    let wanted = null;
    let shown = null;
    let sending = false;

    const send = async day => {
        wanted = day;
        if (sending) return;
        sending = true;
        try {
            while (wanted !== shown && !stop.signal.aborted) {
                await new Promise(requestAnimationFrame);
                const next = wanted;
                await reference.invokeMethodAsync("SelectDay", next);
                shown = next;
            }
        } catch {
            // The component can be disposed while a move is on its way.
        } finally {
            sending = false;
        }
    };

    const follow = event => {
        const box = chart.getBoundingClientRect();
        const days = Number(chart.getAttribute("aria-valuemax"));
        void send(Math.max(0, Math.min(days - 1, Math.floor((event.clientX - box.left) / box.width * days))));
    };

    chart.addEventListener("pointerdown", follow, options);
    chart.addEventListener("pointermove", follow, options);
    // A tapped day stays until the next tap elsewhere; a mouse that leaves, or a swipe that turns into scrolling, lets go of it.
    chart.addEventListener("pointerleave", event => { if (event.pointerType === "mouse") void send(null); }, options);
    chart.addEventListener("pointercancel", () => void send(null), options);
    document.addEventListener("pointerdown", event => { if (!chart.contains(event.target)) void send(null); }, options);
    chart.addEventListener("focusout", () => { shown = undefined; void send(null); }, options);
    chart.addEventListener("keydown", event => {
        if (!keys.has(event.key) || event.ctrlKey || event.metaKey || event.altKey) return;
        event.preventDefault();
        wanted = shown = undefined;
        reference.invokeMethodAsync("MoveDay", event.key).catch(() => { });
    }, options);

    return { detach: () => stop.abort() };
}
