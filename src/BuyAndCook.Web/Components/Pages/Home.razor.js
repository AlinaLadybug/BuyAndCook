export function open(dialog) {
    if (!dialog.dataset.ready) {
        dialog.dataset.ready = 'true';
        // A click that starts and ends on the dialog itself is a click on the backdrop.
        let pressed = null;
        dialog.addEventListener('pointerdown', event => pressed = event.target);
        dialog.addEventListener('click', event => {
            if (event.target === dialog && pressed === dialog) dialog.close();
        });
    }
    if (!dialog.open) dialog.showModal();
    dialog.querySelector('.ui-panel-scroll').scrollTop = 0;
}

// The dialog is gone when the address left the page.
export function close(dialog) {
    dialog?.close();
}

export function isOpen(dialog) {
    return dialog?.open === true;
}

// The button that opened a recipe may be gone by the time it closes.
export function keepFocusIn(dialog, target) {
    if (dialog?.open && !dialog.contains(document.activeElement)) target.focus();
}

// Checked here, at the moment of writing: a queued write must not rewrite the address of another page.
export function replaceAddress(address) {
    if (location.pathname !== new URL(address, location.origin).pathname) return;
    history.replaceState(null, '', address);
}

// The button that added cards moves away or disappears, so the first new card takes the focus.
// The call may come late: whoever has moved on to a field or a recipe keeps the focus and the place.
export function focusCard(grid, index) {
    // On the body: the button is gone with the last page, and Safari does not focus a button on click.
    const active = document.activeElement;
    if (document.querySelector('dialog[open]') || (active !== document.body && !active.closest('.ui-more'))) return;

    const card = grid?.children[index]?.querySelector('.ui-card-open');
    card?.focus({ preventScroll: true });
    if (!card || document.activeElement !== card) return;

    card.scrollIntoView({ block: 'nearest' });
    // A card taller than the free space leaves its name under a fixed bar.
    card.querySelector('.ui-card-name').scrollIntoView({ block: 'nearest' });
}

// When the hero appears or disappears, the search field must not jump out of view.
export function keepInView(element) {
    if (element.getBoundingClientRect().top < 0) element.scrollIntoView({ block: 'start' });
}

// A view setting of the device. Storage may be blocked: the list then starts grouped.
export function readListView() {
    try {
        return localStorage.getItem('list-view');
    } catch {
        return null;
    }
}

export function saveListView(view) {
    try {
        localStorage.setItem('list-view', view);
    } catch {
        // Not remembered.
    }
}

export function select(field) {
    field?.focus();
    field?.select();
}

export function printPage() {
    window.print();
}
