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

// A field's text goes to the server twice in one message: a paste too big for it is refused here,
// before it is in the field. Nothing is cut.
export function limitPaste(form, component, max) {
    const check = (event, data, replaces) => {
        const field = event.target;
        if (!field.matches?.('input, textarea')) return;
        const selected = replaces ? (field.selectionEnd ?? 0) - (field.selectionStart ?? 0) : 0;
        if (field.value.length - selected + (data?.getData('text') ?? '').length <= max) return;
        event.preventDefault();
        component.invokeMethodAsync('RefusePaste', field.dataset.key);
    };
    form.addEventListener('paste', event => check(event, event.clipboardData, true));
    form.addEventListener('drop', event => check(event, event.dataTransfer, false));
}
