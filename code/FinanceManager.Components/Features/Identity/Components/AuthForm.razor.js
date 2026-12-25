export function readFields(form) {
    // Autofill can update the DOM without notifying Blazor.
    return Object.fromEntries(new FormData(form));
}

export function focusError(form) {
    // A rejected sign-in names no field, so the password is ready to be typed again.
    const target = form.querySelector('[aria-invalid="true"]')
        ?? form.querySelector('input[autocomplete$="password"]')
        ?? form.querySelector('input');
    target?.focus();
    target?.select();
}
