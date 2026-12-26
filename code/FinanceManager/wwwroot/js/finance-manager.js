window.financeManager = window.financeManager || {};

window.financeManager.downloadFileFromBase64 = function (fileName, contentType, base64Content) {
    const byteCharacters = atob(base64Content);
    const byteNumbers = new Array(byteCharacters.length);

    for (let i = 0; i < byteCharacters.length; i++) {
        byteNumbers[i] = byteCharacters.charCodeAt(i);
    }

    const byteArray = new Uint8Array(byteNumbers);
    const blob = new Blob([byteArray], { type: contentType });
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

// iOS resizes and pans the visual viewport for its keyboard without resizing fixed overlays.
if (window.visualViewport) {
    const viewport = window.visualViewport;
    const updateTransactionViewport = () => {
        if (viewport.scale !== 1) return;
        const root = document.documentElement;
        root.style.setProperty('--fm-visual-height', viewport.height + 'px');
        root.style.setProperty('--fm-visual-top', viewport.offsetTop + 'px');
        const field = document.activeElement;
        const dialog = field?.closest('.fm-transaction-dialog');
        if (dialog && field.matches('input, textarea')) {
            const bounds = dialog.getBoundingClientRect();
            const footer = Array.from(dialog.querySelectorAll('.fm-dialog-save, .form-actions'))
                .find(actions => actions.getClientRects().length > 0);
            const bottom = Math.min(bounds.bottom, footer?.getBoundingClientRect().top ?? bounds.bottom);
            const fieldBounds = field.getBoundingClientRect();
            if (fieldBounds.bottom > bottom || fieldBounds.top < bounds.top)
                field.scrollIntoView({ block: 'center', inline: 'nearest' });
        }
    };
    viewport.addEventListener('resize', updateTransactionViewport);
    viewport.addEventListener('scroll', updateTransactionViewport);
    updateTransactionViewport();
}
