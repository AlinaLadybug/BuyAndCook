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

// Centred, so that the text beside it is seen too. focus() alone does not scroll to what has the focus already.
export function show(id) {
    const element = document.getElementById(id);
    element?.scrollIntoView({ block: 'center' });
    element?.focus({ preventScroll: true });
}

// Focus on the question, not on a button: Enter alone answers nothing. Closing gives the focus back.
export function ask(dialog) {
    if (dialog.open) return;
    dialog.showModal();
    dialog.focus();
}

export function close(dialog) {
    dialog.close();
}

// A field's text goes to the server twice in one message: a paste too big for it is refused here,
// before it is in the field. Nothing is cut. The message is measured as sent, as JSON in UTF-8, where a
// control character takes six bytes; the server takes 128 KB (Program.cs).
export function limitPaste(form, component, max) {
    const tooBig = text => text.length > max || 2 * new TextEncoder().encode(JSON.stringify(text)).length > 112 * 1024;
    const check = (event, data, replaces) => {
        const field = event.target;
        if (!field.matches?.('input, textarea')) return;
        // Null for an input of a kind that tells no selection: nothing counts as replaced then.
        const start = (replaces ? field.selectionStart : null) ?? field.value.length;
        const end = (replaces ? field.selectionEnd : null) ?? start;
        if (!tooBig(field.value.slice(0, start) + (data?.getData('text') ?? '') + field.value.slice(end))) return;
        event.preventDefault();
        component.invokeMethodAsync('RefusePaste', field.dataset.key);
    };
    form.addEventListener('paste', event => check(event, event.clipboardData, true));
    form.addEventListener('drop', event => check(event, event.dataTransfer, false));
}

// The fields lock at the press itself: on a slow line the server's word comes too late, and what is typed
// meanwhile would be lost. The server unlocks them after a failure.
export function lockOnSave(form) {
    form.addEventListener('click', event => {
        const button = event.target.closest('[data-save]');
        if (!button) return;
        // Safari does not focus a pressed button, and the field that had the focus is about to be locked.
        button.focus();
        form.presses = (form.presses ?? 0) + 1;
        form.querySelector('[data-fields]').disabled = true;
    });
}

// A lost connection can take a press or an unlock with it: when it is back, the server says whether the fields wait.
export function followServer(form, component) {
    const modal = document.getElementById('components-reconnect-modal');
    const sync = async event => {
        if (event.detail.state !== 'hide') return;
        if (!form.isConnected) {
            modal.removeEventListener('components-reconnect-state-changed', sync);
            return;
        }
        const presses = form.presses;
        // The question about leaving stands beside the form.
        const asking = form.parentElement.querySelector('dialog.ui-modal').open;
        // A press made while the answer was on its way locks for itself.
        if (!await component.invokeMethodAsync('IsBusy', asking) && presses === form.presses) unlock(form);
    };
    if (!modal) return;
    // One form at a time: the listener of an earlier one goes now, not at the next reconnect.
    modal.removeEventListener('components-reconnect-state-changed', modal.follower);
    modal.follower = sync;
    modal.addEventListener('components-reconnect-state-changed', sync);
}

export function unlock(form) {
    form.querySelector('[data-fields]').disabled = false;
}

// Safari does not focus a pressed button. A yes to the replacement locks the fields of the other form at the
// press, as a save does: the server's "hold" comes too late on a slow line.
export function keepFocusOnImport(form, recipe) {
    form.addEventListener('click', event => {
        const button = event.target.closest('[data-import], [data-replace]');
        button?.focus();
        if (!button?.matches('[data-replace]')) return;
        recipe.presses = (recipe.presses ?? 0) + 1;
        recipe.querySelector('[data-fields]').disabled = true;
    });
}

// The fields wait while an import takes their place; release gives back the focus the lock took.
export function hold(form) {
    const fields = form.querySelector('[data-fields]');
    form.held = fields.contains(document.activeElement) ? document.activeElement : null;
    fields.disabled = true;
}

export function release(form, refocus) {
    unlock(form);
    if (refocus) form.held?.focus();
    form.held = null;
}

export function reveal(id) {
    document.getElementById(id)?.scrollIntoView({ block: 'nearest' });
}
