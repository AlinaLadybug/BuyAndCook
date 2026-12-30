// The draft survives a reload, also the one Blazor makes when the server has forgotten the page.
export function saveDraft(key, json) {
    try {
        sessionStorage.setItem(key, json);
    } catch {
        // Storage may be blocked or full: the form works without it.
    }
}

// Bytes, sent as a stream: a long recipe is over the size limit of one message. An empty stream is an error.
export function readDraft(key) {
    try {
        return new TextEncoder().encode(sessionStorage.getItem(key) ?? '{}');
    } catch {
        return new TextEncoder().encode('{}');
    }
}

export function clearDraft(key) {
    try {
        sessionStorage.removeItem(key);
    } catch {
        // Nothing was kept.
    }
}

export function focus(id) {
    document.getElementById(id)?.focus();
}
