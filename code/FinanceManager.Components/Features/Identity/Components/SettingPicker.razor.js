// What the picker cannot do from .NET: keep single keys from their default action, and scroll the list only when it has to.
export function attach(input) {
    input.addEventListener("keydown", event => {
        // Enter would also press the button that gets the focus back; the arrows would move the text cursor.
        if (["Enter", "ArrowUp", "ArrowDown"].includes(event.key)) event.preventDefault();
    });
    // Both live as long as the field, so there is nothing to detach.
    new MutationObserver(() => {
        const id = input.getAttribute("aria-activedescendant");
        if (id) document.getElementById(id)?.scrollIntoView({ block: "nearest" });
    }).observe(input, { attributeFilter: ["aria-activedescendant"] });
}
