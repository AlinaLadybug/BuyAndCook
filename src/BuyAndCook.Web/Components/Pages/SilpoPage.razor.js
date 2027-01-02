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

// Chrome on Android tablets asks for desktop sites by default: then only "Linux" and the touch screen remain.
export function isAndroid() {
    const agent = navigator.userAgent;
    return agent.includes('Android') || (agent.includes('Linux') && navigator.maxTouchPoints > 0);
}

// Scrolls only as far as needed, and keeps clear of the tab bar (scroll-padding in ui.css).
export function show() {
    const message = document.querySelector('[data-testid="silpo-message"]');
    // In the stuck total it is on screen already: scroll-padding would still send the page on to the end of the list.
    const total = message?.closest('.ui-silpo-total');
    if (total && getComputedStyle(total).position === 'sticky' && message.getBoundingClientRect().bottom <= innerHeight) return;
    message?.scrollIntoView({ block: 'nearest' });
}

// After a pick: the next thing to do, clear of the tab bar and only as far as needed.
export function showStep() {
    const behavior = matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth';
    [...document.querySelectorAll('.ui-silpo [data-step]')].pop()?.scrollIntoView({ block: 'nearest', behavior });
}
