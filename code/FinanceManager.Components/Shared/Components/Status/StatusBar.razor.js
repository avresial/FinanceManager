// What the status bar cannot do from .NET: Ctrl+Z or Cmd+Z for the whole page, and giving the focus back when the button that
// had it leaves with its message.
const typesText = element => element.matches("textarea, select, input:not([type=checkbox], [type=radio], [type=button])") || element.isContentEditable;

export function attach(root) {
    const stop = new AbortController();
    const signal = stop.signal;
    let before = null; // what had the focus before the bar
    let hadFocus = false;

    document.addEventListener("keydown", event => {
        if (!(event.ctrlKey || event.metaKey) || event.shiftKey || event.altKey || event.key.toLowerCase() !== "z") return;
        // A field undoes its own typing, and an open dialog comes first.
        if (event.defaultPrevented || event.repeat || typesText(event.target) || document.querySelector(".mud-dialog")) return;
        const undo = root.querySelector("[data-status-undo]");
        if (!undo) return;
        event.preventDefault();
        undo.click();
    }, { signal });

    root.addEventListener("focusin", event => {
        if (event.relatedTarget && !root.contains(event.relatedTarget)) before = event.relatedTarget;
        hadFocus = true;
    }, { signal });
    root.addEventListener("focusout", event => { if (event.relatedTarget) hadFocus = false; }, { signal });
    root.addEventListener("pointerdown", () => { before ??= document.activeElement; }, { signal, capture: true });

    const observer = new MutationObserver(() => {
        if (!hadFocus || root.contains(document.activeElement)) return;
        hadFocus = false;
        // A page that moved the focus itself knows better.
        if (document.activeElement && document.activeElement !== document.body) return;
        const target = before?.isConnected && before !== document.body ? before : document.querySelector("h1");
        before = null;
        target?.focus({ preventScroll: true });
    });
    observer.observe(root, { childList: true, subtree: true });

    return {
        detach() {
            stop.abort();
            observer.disconnect();
        }
    };
}
