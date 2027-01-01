// Caution! Be sure you understand the caveats before publishing an application with
// offline support. See https://aka.ms/blazor-offline-considerations

self.importScripts('./service-worker-assets.js');
self.addEventListener('install', event => event.waitUntil(onInstall(event)));
self.addEventListener('activate', event => event.waitUntil(onActivate(event)));
self.addEventListener('fetch', event => event.respondWith(onFetch(event)));

const cacheNamePrefix = 'offline-cache-';
const cacheName = `${cacheNamePrefix}${self.assetsManifest.version}`;
// Scope: boot assets only (#554) — the WASM runtime and assemblies, boot scripts,
// configuration, styles/fonts, index.html and the PWA installation metadata. Other
// images and media are intentionally left to the regular browser cache.
const offlineAssetsInclude = [/\.dll$/, /\.wasm$/, /\.html$/, /\.js$/, /\.json$/, /\.css$/, /\.woff2?$/, /\.dat$/, /\.blat$/, /\.ico$/, /manifest\.webmanifest$/, /android-chrome-\d+x\d+\.png$/];
const offlineAssetsExclude = [/^service-worker\.js$/];
const reuseGroupSize = 8;
const updateDownloads = 2;

// Replace with your base path if you are hosting on a subfolder. Ensure there is a trailing '/'.
const base = "/";
const baseUrl = new URL(base, self.origin);
const manifestUrlList = self.assetsManifest.assets.map(asset => new URL(asset.url, baseUrl).href);

// Update strategy (#1294): a newly deployed service worker waits until every tab running the old version is
// closed, or until the user accepts the "New version available" prompt in one of them (js/app-update.js).
// It never calls skipWaiting on install, so no tab changes version without being asked.
self.addEventListener('message', event => {
    if (event.data === 'activate-update') self.skipWaiting();
});

async function onInstall(event) {
    console.info('Service worker: Install');

    const assets = self.assetsManifest.assets
        .filter(asset => offlineAssetsInclude.some(pattern => pattern.test(asset.url)))
        .filter(asset => !offlineAssetsExclude.some(pattern => pattern.test(asset.url)));

    // Newest first. It can include a cache with this name, left behind by an install the browser stopped.
    const sourceCaches = (await caches.keys()).filter(key => key.startsWith(cacheNamePrefix)).reverse();
    const cacheExisted = sourceCaches.includes(cacheName);
    const cache = await caches.open(cacheName);

    try {
        // A release changes only some files (#1496). Copy the others, a few at a time to limit memory.
        const missing = [];
        for (let start = 0; start < assets.length; start += reuseGroupSize) {
            await Promise.all(assets.slice(start, start + reuseGroupSize).map(async asset => {
                if (!await copyFromCaches(asset, sourceCaches, cache)) missing.push(asset);
            }));
        }

        // Download the rest. A single failure fails the install, so an incomplete version never takes over.
        const requests = missing.map(asset => new Request(asset.url, { integrity: asset.hash, cache: 'no-cache' }));
        // With nothing to reuse (first install) download everything at once. An update runs behind an open
        // page, so it leaves connections and bandwidth for that page.
        if (requests.length === assets.length) await cache.addAll(requests);
        else await addFewAtATime(cache, requests);

        // Accepting an older waiting version deletes every other cache, including this one.
        if (!await caches.has(cacheName)) throw new Error('The cache was removed during install.');
    } catch (error) {
        if (!cacheExisted) await caches.delete(cacheName);
        throw error;
    }
}

// Like cache.addAll, with a limited number of downloads in flight. It settles only when none are left running.
async function addFewAtATime(cache, requests) {
    const queue = [...requests];
    let failed = false;
    const results = await Promise.allSettled(Array.from({ length: updateDownloads }, async () => {
        while (!failed && queue.length > 0) {
            try {
                await cache.add(queue.shift());
            } catch (error) {
                failed = true;
                throw error;
            }
        }
    }));
    const failure = results.find(result => result.status === 'rejected');
    if (failure) throw failure.reason;
}

// Copies the file only when its bytes still match the manifest, so a damaged or outdated entry is downloaded.
// HTML is always downloaded: the page takes its security headers from that response, and they can change alone.
async function copyFromCaches(asset, sourceCaches, target) {
    if (asset.url.endsWith('.html')) return false;

    for (const sourceCache of sourceCaches) {
        try {
            const response = await caches.match(asset.url, { cacheName: sourceCache });
            if (!response || !response.ok || response.redirected) continue;

            const copy = response.clone();
            const digest = await crypto.subtle.digest('SHA-256', await response.arrayBuffer());
            if (`sha256-${btoa(String.fromCharCode(...new Uint8Array(digest)))}` !== asset.hash) continue;

            await target.put(asset.url, copy);
            return true;
        } catch (error) {
            console.warn('Service worker: could not reuse a cached file, downloading it instead.', asset.url, error);
        }
    }

    return false;
}

async function onActivate(event) {
    console.info('Service worker: Activate');

    // Delete unused caches
    const cacheKeys = await caches.keys();
    await Promise.all(cacheKeys
        .filter(key => key.startsWith(cacheNamePrefix) && key !== cacheName)
        .map(key => caches.delete(key)));
}

async function onFetch(event) {
    let cachedResponse = null;
    if (event.request.method === 'GET') {
        // For all navigation requests, try to serve index.html from cache,
        // unless that request is for an offline resource or a server-rendered
        // endpoint (API routes, SignalR hubs, OAuth endpoints).
        const shouldServeIndexHtml = event.request.mode === 'navigate'
            && !manifestUrlList.some(url => url === event.request.url)
            && !event.request.url.includes('/api/')
            && !event.request.url.includes('/hubs/')
            && !new URL(event.request.url).pathname.startsWith('/connect/');

        const request = shouldServeIndexHtml ? 'index.html' : event.request;
        const cache = await caches.open(cacheName);
        cachedResponse = await cache.match(request);
    }

    return cachedResponse || fetch(event.request);
}
