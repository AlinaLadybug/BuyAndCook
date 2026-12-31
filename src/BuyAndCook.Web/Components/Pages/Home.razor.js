export function open(dialog) {
    if (!dialog.dataset.ready) {
        dialog.dataset.ready = 'true';
        // A click that starts and ends on the dialog itself is a click on the backdrop.
        let pressed = null;
        dialog.addEventListener('pointerdown', event => pressed = event.target);
        dialog.addEventListener('click', event => {
            if (event.target === dialog && pressed === dialog) dialog.close();
        });
        // A second press before the panel closes would add the same step to Back again.
        dialog.addEventListener('click', event => {
            const link = event.target.closest('.ui-author-link');
            if (link?.href === location.href) event.preventDefault();
            else if (link && event.detail > 0) dropRepeat(event);
        });
        // A phone's double tap: the question scrolls under the finger, and WebKit counts each tap as the first.
        dialog.addEventListener('click', event => {
            if (event.detail > 0 && event.target.closest('[data-ask-delete]')) dropRepeat(event, '[data-ask-delete]');
            // After either answer the content moves, or the panel closes: a second press must not reach what comes there.
            if (event.detail > 0 && event.target.closest('.ui-ask button')) dropRepeat(event);
        });
        // A double Enter or Space: the panel may close in between, and the focus is then back on the button that opened it.
        // Enter presses a button on the way down, Space on release: each guard starts where the press counts.
        const guard = event => {
            const key = event.type === 'keydown' ? 'Enter' : ' ';
            const button = event.key === key && !event.repeat && event.target.closest('[data-once-press]');
            if (!button) return;
            if (button.dataset.oncePress) dropSecondPress(button.dataset.oncePress);
            if (key === 'Enter') dropHeldEnter();
        };
        dialog.addEventListener('keydown', guard);
        dialog.addEventListener('keyup', guard);
        // Not through the server: Safari allows sharing and copying only inside the click itself.
        dialog.addEventListener('click', event => {
            const button = event.target.closest('[data-share], [data-copy], [data-print]');
            if (button?.hasAttribute('data-share')) share(button);
            else if (button?.hasAttribute('data-copy')) copyList(button);
            else if (button) window.print();
        });
    }
    if (!dialog.open) dialog.showModal();
    dialog.querySelector('.ui-panel-scroll').scrollTop = 0;
}

// The panel closes under a double press: one repeat near the same point must not reach what was behind.
// A second tap has detail 1, so time and distance tell. A key press (detail 0) is never such a repeat.
// "harmless": where a repeat may still arrive.
function dropRepeat(first, harmless) {
    const repeated = event => {
        if (event.detail === 0 || Math.hypot(event.clientX - first.clientX, event.clientY - first.clientY) > 30) return false;
        return !harmless || !event.target.closest(harmless);
    };
    // The answer may be on screen before the second press: its mousedown would take the focus from where it was put.
    const hold = event => {
        if (repeated(event)) event.preventDefault();
    };
    const drop = event => {
        if (!repeated(event)) return;
        event.preventDefault();
        event.stopPropagation();
        stop();
    };
    const stop = () => {
        window.removeEventListener('mousedown', hold, true);
        window.removeEventListener('click', drop, true);
    };
    window.addEventListener('mousedown', hold, true);
    window.addEventListener('click', drop, true);
    setTimeout(stop, 500);
}

// An Enter or a Space on the opening button soon after is the same double press.
// The time counts from when the first press took effect.
let droppingPress = false;

function dropSecondPress(opener) {
    if (droppingPress) return;
    droppingPress = true;
    const drop = event => {
        if ((event.key !== 'Enter' && event.key !== ' ') || !event.target.matches(opener)) return;
        event.preventDefault();
        event.stopPropagation();
        if (event.type === 'keydown' && event.key === ' ') {
            window.addEventListener('keydown', dropRelease, true);
            window.addEventListener('keyup', dropRelease, true);
        }
    };
    window.addEventListener('keydown', drop, true);
    window.addEventListener('keyup', drop, true);
    setTimeout(() => {
        window.removeEventListener('keydown', drop, true);
        window.removeEventListener('keyup', drop, true);
        droppingPress = false;
    }, 500);
}

// A button is pressed by Space on release, and a dropped press may be released after the time is up.
function dropRelease(event) {
    // A new press that is not dropped: the release was lost, say to another window.
    if (event.key !== ' ' || (event.type === 'keydown' && (event.repeat || event.defaultPrevented))) return;
    if (event.type === 'keyup') event.preventDefault();
    window.removeEventListener('keydown', dropRelease, true);
    window.removeEventListener('keyup', dropRelease, true);
}

// A held Enter repeats on whatever takes the focus after the panel closes: no repeat counts until the release.
function dropHeldEnter() {
    const drop = event => {
        if (event.key !== 'Enter' || !event.repeat) return;
        event.preventDefault();
        event.stopPropagation();
    };
    const stop = event => {
        if (event.key !== 'Enter') return;
        window.removeEventListener('keydown', drop, true);
        window.removeEventListener('keyup', stop, true);
    };
    window.addEventListener('keydown', drop, true);
    window.addEventListener('keyup', stop, true);
}

async function share(button) {
    const box = button.closest('.ui-share');
    const status = box.querySelector('[data-share-status]');
    const field = box.querySelector('[data-share-field]');
    const { title, url } = button.dataset;
    status.textContent = '';
    field.hidden = true;
    if (navigator.share) {
        try {
            await navigator.share({ title, url });
            return;
        } catch (error) {
            // The person closed the share sheet, or pressed again while it is still open.
            if (error.name === 'AbortError' || error.name === 'InvalidStateError') return;
        }
    }
    await copy(url, status, field, field.querySelector('input'),
        'Посилання скопійовано', 'Браузер не дав скопіювати. Адресу вже виділено: скопіюй її сам.');
}

function copyList(button) {
    const result = button.closest('.ui-products').querySelector('[data-copy-result]');
    const status = result.querySelector('[role="status"]');
    const field = result.querySelector('textarea');
    const text = button.dataset.copy;
    status.textContent = '';
    field.hidden = true;
    if (!text) {
        status.textContent = 'Усе вже куплено, копіювати нічого.';
        return;
    }
    field.value = text;
    copy(text, status, field, field,
        'Список скопійовано.', 'Браузер не дав скопіювати. Текст уже виділено: скопіюй його сам.');
}

// Copies the text; a browser that refuses gets the hidden block with it, selected.
async function copy(text, status, block, field, done, refused) {
    try {
        await navigator.clipboard.writeText(text);
        status.textContent = done;
    } catch {
        block.hidden = false;
        field.focus();
        field.select();
        status.textContent = refused;
    }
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

    // The new cards appear where the button was. A top outside the viewport means the person has scrolled away.
    const { top } = card.getBoundingClientRect();
    if (top < 0 || top > innerHeight) return;

    card.scrollIntoView({ block: 'nearest' });
    // A card taller than the free space leaves its name under a fixed bar.
    card.querySelector('.ui-card-name').scrollIntoView({ block: 'nearest' });
}

// The call may come late: whoever has moved on from the pressed button keeps the focus.
export function focusInstead(button, target) {
    const active = document.activeElement;
    // A heading above the results takes the focus without pulling the page up to it.
    if (active === button || active === document.body) target?.focus({ preventScroll: target.tagName === 'H1' });
}

// An empty select here is the older answer: put the newer choice back.
export function restoreChoice(select, value) {
    if (select?.value === '') select.value = value;
}

// When the hero appears or disappears, the search field must not jump out of view.
export function keepInView(element) {
    if (element.getBoundingClientRect().top < 0) element.scrollIntoView({ block: 'start' });
}

// The pressed category may be outside a narrow row. Only the row moves: not the page, not the focus.
export async function showTab(row) {
    // A font that arrives late changes the widths.
    const before = row?.scrollLeft;
    await document.fonts.ready;
    // Scrolled by hand meanwhile: it stays there.
    if (row?.scrollLeft !== before) return;
    const tab = row?.querySelector('[aria-pressed="true"]');
    if (!tab) return;

    const box = row.getBoundingClientRect();
    const { left, right } = tab.getBoundingClientRect();
    // The room the row keeps at its ends stays beside the tab.
    const edge = parseFloat(getComputedStyle(row).paddingLeft);
    if (left < box.left) row.scrollLeft += left - box.left - edge;
    else if (right > box.right) row.scrollLeft += right - box.right + edge;
}

// From the top, so that the button under the heading and the results are on a small screen too.
export function showFromTop(heading) {
    heading?.focus({ preventScroll: true });
    heading?.scrollIntoView({ block: 'start' });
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

export function printPage() {
    window.print();
}
