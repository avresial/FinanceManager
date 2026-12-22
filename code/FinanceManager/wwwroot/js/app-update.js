// Finds out when a newly deployed version is ready and switches to it when the user asks (#1294).
// Driven by the AppUpdatePrompt component; the service worker itself never takes over on its own.
(function () {
    const checkEveryMilliseconds = 60 * 60 * 1000;
    // The old worker finishes its open requests before the new one takes over, so do not wait for it forever.
    const takeoverTimeoutMilliseconds = 5000;

    window.financeManager = window.financeManager || {};
    let registration = null;
    let subscriber = null;
    let updateReady = false;
    let applying = false;
    let reloading = false;
    let checkedAt = 0;

    const reloadOnce = () => {
        if (reloading) return;
        reloading = true;
        window.location.reload();
    };

    const announce = () => {
        updateReady = true;
        subscriber?.invokeMethodAsync('ShowUpdate').catch(() => { /* component already disposed */ });
    };

    // Without a controller the page came straight from the server, so it already is the newest version.
    const announceWaitingWorker = () => {
        if (registration.waiting && navigator.serviceWorker.controller) announce();
    };

    const check = () => {
        if (Date.now() - checkedAt < checkEveryMilliseconds) return;
        checkedAt = Date.now();
        registration.update().catch(() => { /* offline; the next check tries again */ });
    };

    window.financeManager.startAppUpdates = async function () {
        if (!('serviceWorker' in navigator)) return;

        // Another tab switched to the new version. This one keeps running the old app, so it asks as well
        // instead of reloading under the user's hands.
        let wasControlled = navigator.serviceWorker.controller !== null;
        navigator.serviceWorker.addEventListener('controllerchange', () => {
            if (applying) reloadOnce();
            else if (wasControlled) announce();
            wasControlled = true;
        });

        try {
            registration = await navigator.serviceWorker.register('service-worker.js', { updateViaCache: 'none' });
        } catch (error) {
            console.warn('Service worker registration failed:', error);
            return;
        }

        const watchInstall = () => {
            const worker = registration.installing;
            worker?.addEventListener('statechange', () => {
                if (worker.state === 'installed') announceWaitingWorker();
            });
        };
        registration.addEventListener('updatefound', watchInstall);
        // The browser may have started a download, or finished one, before this script ran.
        watchInstall();
        announceWaitingWorker();

        check();
        // Runs more often than it checks, so a timer that fires slightly early does not skip a whole hour.
        setInterval(check, checkEveryMilliseconds / 12);
        // Timers are paused while a phone or laptop sleeps, so also check on return.
        document.addEventListener('visibilitychange', () => {
            if (document.visibilityState === 'visible') check();
        });
    };

    window.financeManager.subscribeAppUpdate = function (dotNetRef) {
        subscriber = dotNetRef;
        if (updateReady) announce();
    };

    window.financeManager.unsubscribeAppUpdate = function () {
        subscriber = null;
    };

    window.financeManager.applyAppUpdate = function () {
        const waiting = registration?.waiting;
        if (!waiting) {
            reloadOnce();
            return;
        }

        applying = true;
        setTimeout(reloadOnce, takeoverTimeoutMilliseconds);
        waiting.postMessage('activate-update');
    };
})();
