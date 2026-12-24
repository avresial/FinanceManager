export function readFields(form) {
    // Autofill can update the DOM without notifying Blazor.
    return Object.fromEntries(new FormData(form));
}

export function focusError(form) {
    const target = form.querySelector('[aria-invalid="true"]') ?? form.querySelector('[role="alert"]');
    target?.focus();
}
