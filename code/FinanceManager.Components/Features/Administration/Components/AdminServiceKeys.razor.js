export function isWide() {
    return matchMedia("(min-width: 1280px)").matches;
}

export function focus(root, returnTo) {
    const target = returnTo === null
        ? root.querySelector("#service-card-title")
        : [...root.querySelectorAll("[data-service]")].find(row => row.dataset.service === returnTo);
    target?.focus({ preventScroll: true });
}
