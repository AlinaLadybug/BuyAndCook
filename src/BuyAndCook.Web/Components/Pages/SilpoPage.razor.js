// aria-disabled keeps the focus but still sends the press: stop it here, before Blazor hears it.
// Enter in a form presses its submit button, so this covers it too.
function refuse(event) {
    if (event.target.closest('.ui-silpo [aria-disabled="true"]')) {
        event.preventDefault();
        event.stopImmediatePropagation();
    }
}

// While the suggestions are open the arrows move through them, not the caret.
function keepCaret(event) {
    if ((event.key === 'ArrowUp' || event.key === 'ArrowDown') && event.target.matches('.ui-silpo [role="combobox"][aria-expanded="true"]')) {
        event.preventDefault();
    }
}

export function start() {
    document.addEventListener('click', refuse, true);
    document.addEventListener('keydown', keepCaret, true);
}

export function stop() {
    document.removeEventListener('click', refuse, true);
    document.removeEventListener('keydown', keepCaret, true);
}

// The open list, or its active option, clear of the tab bar.
export function reveal() {
    (document.querySelector('.ui-suggest [aria-selected="true"]') ?? document.querySelector('.ui-suggest [role="listbox"]:not([hidden])'))
        ?.scrollIntoView({ block: 'nearest' });
}

// Scrolls only as far as needed, and keeps clear of the tab bar (scroll-padding in ui.css).
export function show() {
    document.querySelector('[data-testid="silpo-message"]')?.scrollIntoView({ block: 'nearest' });
}
