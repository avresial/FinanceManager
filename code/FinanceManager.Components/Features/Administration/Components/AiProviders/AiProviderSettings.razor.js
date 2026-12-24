// Scrolls just enough to show the field being typed in together with the Save row, which opens below the last field.
// Runs when the row opens and again when it has unfolded, because typing can stop the first scroll.
export function reveal(form) {
    scrollToRow(form);
    const unfolded = parseFloat(getComputedStyle(form).getPropertyValue("--fm-motion-open")) || 0;
    setTimeout(() => form.querySelector(".fm-fold--open") && scrollToRow(form), unfolded + 20);
}

function scrollToRow(form) {
    const field = document.activeElement?.closest(".fm-settings-field");
    const actions = form.querySelector(".fm-settings-save .fm-ai-actions");
    if (!actions || !form.contains(field)) return;

    // The visual viewport leaves out the on-screen keyboard. On small screens the bottom bar and a message cover the bottom.
    const view = window.visualViewport;
    const bar = document.querySelector(".mud-appbar")?.getBoundingClientRect().bottom ?? 0;
    const message = document.querySelector("#mud-snackbar-container .mud-snackbar")?.getBoundingClientRect().top ?? 0;
    const top = Math.max(bar, view.offsetTop) + 8;
    const bottomBar = document.querySelector(".fm-bottom-nav")?.getBoundingClientRect().top ?? Infinity;
    const bottom = Math.min(view.offsetTop + view.height, bottomBar);
    const end = (message > (top + bottom) / 2 ? Math.min(bottom, message) : bottom) - 8;

    const fieldTop = field.getBoundingClientRect().top;
    const row = form.querySelector(".fm-settings-save");
    const actionsBottom = row.getBoundingClientRect().top + actions.offsetHeight;
    const distance = fieldTop < top ? fieldTop - top : actionsBottom > end ? Math.min(actionsBottom - end, fieldTop - top) : 0;
    if (Math.abs(distance) >= 1) window.scrollBy({ top: distance });
}
