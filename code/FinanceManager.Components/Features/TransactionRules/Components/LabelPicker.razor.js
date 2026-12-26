// What the picker cannot do from .NET: keep single keys from their default action, and scroll its list into view.
export function attach(input) {
    input.addEventListener("keydown", event => {
        // This Enter only ends the input of a character (229: Safari says so after the end), so it chooses nothing.
        if (event.key === "Enter" && (event.isComposing || event.keyCode === 229)) {
            event.preventDefault();
            event.stopPropagation();
            return;
        }
        // Enter would save the rule; the arrows would move the text cursor.
        if (["Enter", "ArrowUp", "ArrowDown"].includes(event.key)) event.preventDefault();
        // Escape closes the open list first, and the card only after that.
        if (event.key === "Escape" && input.getAttribute("aria-expanded") === "true") event.preventDefault();
    });
    // Both live as long as the field, so there is nothing to detach.
    new MutationObserver(changes => {
        const id = input.getAttribute("aria-activedescendant");
        const isOpened = changes.some(change => change.attributeName === "aria-expanded") && input.getAttribute("aria-expanded") === "true";
        const target = id ?? (isOpened ? input.getAttribute("aria-controls") : null);
        if (target) document.getElementById(target)?.scrollIntoView({ block: "nearest" });
    }).observe(input, { attributeFilter: ["aria-activedescendant", "aria-expanded"] });
}
