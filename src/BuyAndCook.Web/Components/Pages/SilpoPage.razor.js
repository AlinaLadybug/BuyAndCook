// aria-disabled keeps the focus but still sends the press: stop it here, before Blazor hears it.
// Enter in a form presses its submit button, so this covers it too.
function refuse(event) {
    if (event.target.closest('.ui-silpo [aria-disabled="true"]')) {
        event.preventDefault();
        event.stopImmediatePropagation();
    }
}

export function start() {
    document.addEventListener('click', refuse, true);
}

export function stop() {
    document.removeEventListener('click', refuse, true);
}

// Scrolls only as far as needed, and keeps clear of the tab bar (scroll-padding in ui.css).
export function show() {
    document.querySelector('[data-testid="silpo-message"]')?.scrollIntoView({ block: 'nearest' });
}
