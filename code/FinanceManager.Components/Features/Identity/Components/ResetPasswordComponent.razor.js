// Reads the token from the fragment and removes the fragment from the current history entry at once. The history
// state is passed back unchanged, so the router's own bookkeeping is kept.
export function takeTokenFromFragment() {
    if (window.location.hash === '') return null;

    const token = new URLSearchParams(window.location.hash.slice(1)).get('token');
    history.replaceState(history.state, '', window.location.pathname + window.location.search);
    return token;
}
