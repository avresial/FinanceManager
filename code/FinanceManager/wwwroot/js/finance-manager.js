window.financeManager = window.financeManager || {};

window.financeManager.downloadFileFromBase64 = function (fileName, contentType, base64Content) {
    const byteCharacters = atob(base64Content);
    const byteNumbers = new Array(byteCharacters.length);

    for (let i = 0; i < byteCharacters.length; i++) {
        byteNumbers[i] = byteCharacters.charCodeAt(i);
    }

    window.financeManager.downloadFileFromBytes(fileName, contentType, new Uint8Array(byteNumbers));
};

window.financeManager.downloadFileFromBytes = function (fileName, contentType, bytes) {
    const blob = new Blob([bytes], { type: contentType });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    link.style.display = 'none';
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
    setTimeout(() => URL.revokeObjectURL(url), 0);
};

window.financeManager.downloadTextFile = function (fileName, contentType, textContent) {
    const blob = new Blob([textContent], { type: contentType });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    link.style.display = 'none';
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
    setTimeout(() => URL.revokeObjectURL(url), 0);
};

// Fades the bottom of a ScrollFadeArea while its trailing sentinel is scrolled out of view.
window.financeManager.observeScrollFade = function (element) {
    const sentinel = element?.querySelector(':scope > .fm-scroll-fade-sentinel');
    if (!sentinel || !('IntersectionObserver' in window)) {
        return;
    }

    const observer = new IntersectionObserver(entries => {
        const entry = entries[entries.length - 1];
        element.classList.toggle('fm-scroll-fade--active', !entry.isIntersecting);
    }, { root: element });

    observer.observe(sentinel);
    element._fmScrollFadeObserver = observer;
};

window.financeManager.unobserveScrollFade = function (element) {
    element?._fmScrollFadeObserver?.disconnect();
    if (element) {
        delete element._fmScrollFadeObserver;
    }
};

// Tells a LazyMount or InfiniteScrollSentinel component once its element comes within the preload margin of the
// viewport, then stops watching.
window.financeManager.observeLazyMount = function (element, dotNetRef, preloadMargin) {
    if (!element) {
        return;
    }

    const reveal = () => dotNetRef.invokeMethodAsync('Reveal').catch(() => { /* component already disposed */ });
    if (!('IntersectionObserver' in window)) {
        reveal();
        return;
    }

    const observer = new IntersectionObserver(entries => {
        if (!entries.some(entry => entry.isIntersecting)) {
            return;
        }
        observer.disconnect();
        delete element._fmLazyMountObserver;
        reveal();
    }, {
        rootMargin: preloadMargin,
    });

    observer.observe(element);
    element._fmLazyMountObserver = observer;
};

window.financeManager.unobserveLazyMount = function (element) {
    element?._fmLazyMountObserver?.disconnect();
    if (element) {
        delete element._fmLazyMountObserver;
    }
};

// Page readiness for testing agents: <html data-fm-ready="true"> once the routed page has had no API request in
// flight for a short quiet period and has painted. Driven by the PageReadinessSignal component.
(function () {
    const quietMilliseconds = 400;
    let timer = null;

    window.financeManager.setPageBusy = function (busy, navigated) {
        if (busy || navigated) delete document.documentElement.dataset.fmReady;
        clearTimeout(timer);
        if (busy) return;
        timer = setTimeout(() => requestAnimationFrame(() => {
            document.documentElement.dataset.fmReady = 'true';
        }), quietMilliseconds);
    };

    window.financeManager.isReady = () => document.documentElement.dataset.fmReady === 'true';
})();

// Focuses the field a dialog marks as its first one. Touch devices wait for a tap: focusing would open the keyboard.
window.financeManager.focusInitialField = function (container) {
    if (!window.matchMedia('(hover: hover) and (pointer: fine)').matches) return;
    // The focus trap takes the focus while the dialog renders, so the field follows on the next frame.
    requestAnimationFrame(() => container?.querySelector('[data-initial-focus]')?.focus({ preventScroll: true }));
};

// iOS resizes and pans the visual viewport for its keyboard without resizing fixed overlays. The listeners exist only
// while a transaction dialog is open: they start with it and closeTransactionDialog ends them.
window.financeManager.openTransactionDialog = function (dialog) {
    window.financeManager.focusInitialField(dialog);

    const viewport = window.visualViewport;
    if (!viewport || !dialog) return;
    const root = document.documentElement;
    const listeners = new AbortController();
    window.financeManager._dialogViewport?.abort();
    let height = viewport.height;

    const abort = () => listeners.abort();
    const follow = () => {
        if (!dialog.isConnected) {
            abort();
            root.style.removeProperty('--fm-visual-height');
            root.style.removeProperty('--fm-visual-top');
            return;
        }
        if (viewport.scale !== 1) return;
        root.style.setProperty('--fm-visual-height', viewport.height + 'px');
        root.style.setProperty('--fm-visual-top', viewport.offsetTop + 'px');
    };

    viewport.addEventListener('scroll', follow, { signal: listeners.signal });
    viewport.addEventListener('resize', () => {
        follow();
        // Only the opening keyboard takes this much height. A collapsing toolbar or a scroll must not move the form.
        const keyboardOpened = viewport.scale === 1 && height - viewport.height > 100;
        height = viewport.height;
        const field = document.activeElement;
        if (keyboardOpened && dialog.contains(field) && field.matches('input, textarea'))
            field.scrollIntoView({ block: 'center', inline: 'nearest' });
    }, { signal: listeners.signal });
    window.financeManager._dialogViewport = { abort, follow };
    follow();
};

// Blazor calls this before it takes the dialog off the page, so the check waits a frame. It leaves a dialog that
// opened in the meantime alone.
window.financeManager.closeTransactionDialog = function () {
    requestAnimationFrame(() => window.financeManager._dialogViewport?.follow());
};
