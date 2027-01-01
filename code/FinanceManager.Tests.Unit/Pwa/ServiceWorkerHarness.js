// Runs the published service worker's install handler against in-memory caches and a fake network.
// Usage: node ServiceWorkerHarness.js <service-worker.published.js> <scenario>. Used by ServiceWorkerInstallTests.
const assert = require('node:assert/strict');
const { createHash, webcrypto } = require('node:crypto');
const { readFileSync } = require('node:fs');
const vm = require('node:vm');

const [workerPath, scenarioName] = process.argv.slice(2);
const hashOf = text => 'sha256-' + createHash('sha256').update(text).digest('base64');

const files = { 'index.html': 'page v2', 'app.wasm': 'app v2' };
for (let i = 0; i < 20; i++) files[`library${i}.wasm`] = `library ${i}`;
const newCache = 'offline-cache-new';
const oldCache = 'offline-cache-old';

function world() {
    const stores = new Map();
    const state = { fetched: [], bulk: [], running: 0, maxRunning: 0, failing: new Set(), onFetch: () => { }, putError: null, storageFull: false, matchError: null };

    const download = async request => {
        state.fetched.push(request.url);
        assert.equal(request.cache, 'no-cache', 'the browser cache is checked with the server');
        state.maxRunning = Math.max(state.maxRunning, ++state.running);
        try {
            await new Promise(resolve => setTimeout(resolve, 2));
            state.onFetch(request.url);
            if (state.failing.has(request.url)) throw new TypeError('network error');
            assert.equal(hashOf(files[request.url]), request.integrity, 'integrity of ' + request.url);
            return new Response(files[request.url]);
        } finally {
            state.running--;
        }
    };

    const store = (entries, url, response) => {
        if (state.storageFull) throw new Error('quota exceeded');
        entries.set(url, response);
    };

    const cacheOf = entries => ({
        put: async (url, response) => {
            if (state.putError) throw state.putError;
            store(entries, url, response);
        },
        add: async request => { store(entries, request.url, await download(request)); },
        addAll: async requests => {
            state.bulk.push(requests.length);
            const responses = await Promise.all(requests.map(download));
            requests.forEach((request, i) => store(entries, request.url, responses[i]));
        }
    });

    const caches = {
        keys: async () => [...stores.keys()],
        has: async name => stores.has(name),
        delete: async name => stores.delete(name),
        open: async name => {
            if (!stores.has(name)) stores.set(name, new Map());
            return cacheOf(stores.get(name));
        },
        match: async (url, { cacheName }) => {
            if (state.matchError) throw state.matchError;
            return stores.get(cacheName)?.get(url)?.clone();
        }
    };

    // The previous version: everything is unchanged except the page and the application assembly.
    const seed = (name = oldCache, changed = { 'index.html': 'page v1', 'app.wasm': 'app v1' }) => {
        stores.set(name, new Map(Object.entries({ ...files, ...changed }).map(([url, body]) => [url, new Response(body)])));
        return stores.get(name);
    };

    const install = (crypto = webcrypto) => {
        const listeners = {};
        const self = {
            origin: 'http://app',
            importScripts: () => { },
            addEventListener: (type, listener) => { listeners[type] = listener; },
            assetsManifest: { version: 'new', assets: Object.entries(files).map(([url, body]) => ({ url, hash: hashOf(body) })) }
        };
        class Request {
            constructor(url, options) { Object.assign(this, options, { url }); }
        }
        const console = { info: () => { }, warn: () => { } };
        vm.runInNewContext(readFileSync(workerPath, 'utf8'), { self, caches, crypto, Request, URL, btoa, console });
        let done;
        listeners.install({ waitUntil: promise => { done = promise; } });
        return done;
    };

    // Every file is in the new cache with the bytes the manifest names.
    const assertComplete = async () => {
        const entries = stores.get(newCache);
        assert.ok(entries, 'the new cache exists');
        for (const [url, body] of Object.entries(files)) {
            assert.ok(entries.has(url), url + ' is cached');
            assert.equal(await entries.get(url).clone().text(), body, url);
        }
    };

    return { stores, state, seed, install, assertComplete };
}

const changedOnly = ['app.wasm', 'index.html'];
const sorted = list => [...list].sort();

// A cached copy that cannot be trusted or read must be downloaded, and the install still succeeds.
async function downloads(expected, arrange, crypto) {
    const w = world();
    const entries = w.seed();
    arrange(w, entries);
    await w.install(crypto);
    assert.deepEqual(sorted(w.state.fetched), sorted(expected));
    await w.assertComplete();
}

const everything = Object.keys(files);
const oneBroken = [...changedOnly, 'library3.wasm'];

const scenarios = {
    firstInstall: async () => {
        const w = world();
        await w.install();
        assert.deepEqual(w.state.bulk, [everything.length], 'one addAll with every file');
        await w.assertComplete();
    },
    reusesUnchanged: async () => {
        const w = world();
        w.seed();
        await w.install();
        assert.deepEqual(sorted(w.state.fetched), changedOnly);
        await w.assertComplete();
    },
    // The page takes its security headers from this response, and they can change while the HTML does not.
    unchangedHtml: () => downloads(changedOnly, (_, entries) => entries.set('index.html', new Response(files['index.html']))),
    damaged: () => downloads(oneBroken, (_, entries) => entries.set('library3.wasm', new Response('damaged'))),
    empty: () => downloads(oneBroken, (_, entries) => entries.set('library3.wasm', new Response(''))),
    missing: () => downloads(oneBroken, (_, entries) => entries.delete('library3.wasm')),
    errorResponse: () => downloads(oneBroken, (_, entries) =>
        entries.set('library3.wasm', new Response(files['library3.wasm'], { status: 404 }))),
    redirected: () => downloads(oneBroken, (_, entries) => entries.set('library3.wasm', {
        clone: () => ({ ok: true, redirected: true })
    })),
    unreadable: () => downloads(oneBroken, (_, entries) => entries.set('library3.wasm', {
        clone: () => ({ ok: true, clone: () => null, arrayBuffer: async () => { throw new Error('unreadable'); } })
    })),
    cacheReadFails: () => downloads(everything, w => { w.state.matchError = new Error('read failed'); }),
    copyFails: () => downloads(everything, w => { w.state.putError = new Error('quota'); }),
    noSubtleCrypto: () => downloads(everything, () => { }, {}),
    hashingFails: () => downloads(everything, () => { }, { subtle: { digest: async () => { throw new Error('no'); } } }),
    leftoverPartialCache: () => downloads(changedOnly, w => {
        w.stores.set(newCache, new Map([['library3.wasm', new Response('half')]]));
    }),
    fewAtATime: async () => {
        const w = world();
        w.seed(oldCache, Object.fromEntries(everything.map(url => [url, 'old'])));
        w.stores.get(oldCache).set('library0.wasm', new Response(files['library0.wasm']));
        await w.install();
        assert.equal(w.state.fetched.length, everything.length - 1);
        assert.equal(w.state.maxRunning, 2);
        await w.assertComplete();
    },
    failedDownload: async () => {
        const w = world();
        w.seed();
        w.state.failing.add('app.wasm');
        await assert.rejects(w.install(), /network error/);
        assert.equal(w.state.running, 0, 'no download is left running');
        assert.deepEqual([...w.stores.keys()], [oldCache]);
        w.state.failing.clear();
        await w.install();
        await w.assertComplete();
    },
    storageFull: async () => {
        const w = world();
        w.seed();
        w.state.storageFull = true;
        await assert.rejects(w.install(), /quota exceeded/);
        assert.deepEqual([...w.stores.keys()], [oldCache]);
    },
    failedDownloadKeepsExistingCache: async () => {
        const w = world();
        w.seed(newCache);
        w.state.failing.add('app.wasm');
        await assert.rejects(w.install());
        assert.ok(w.stores.has(newCache), 'it may be the cache the active worker serves');
    },
    cacheDeletedDuringInstall: async () => {
        const w = world();
        w.seed();
        w.state.onFetch = () => w.stores.delete(newCache);
        await assert.rejects(w.install(), /removed during install/);
    }
};

// Node exits normally when a promise never settles, so only a finished scenario may report success.
process.exitCode = 1;
scenarios[scenarioName]().then(
    () => { process.exitCode = 0; },
    error => console.error(error.stack ?? error));
