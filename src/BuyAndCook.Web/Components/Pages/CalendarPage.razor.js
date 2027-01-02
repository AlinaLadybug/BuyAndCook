// A phone opens on today rather than on Monday. Not over anything the person or the browser has chosen:
// a scroll, a touch (data-touched, App.razor) or an entry of the history that was here before (reload, Back).
// The keyboard focus stays where it is.
export function showDay(head) {
    const { dataset } = document.documentElement;
    const leave = scrollY > 0 || 'touched' in dataset || history.state?.calendarOpened
        || !matchMedia('(max-width: 699px)').matches || document.querySelector('dialog[open]');
    delete dataset.touched;
    history.replaceState({ ...history.state, calendarOpened: true }, '');
    if (!leave) head.closest('.ui-day').scrollIntoView({ behavior: 'instant', block: 'start' });
}

// A tab left open overnight: the page draws the day again when the person comes back. No timer.
export function watch(page) {
    const back = () => {
        // A lost connection rejects: the page is then reloaded anyway.
        if (!document.hidden) page.invokeMethodAsync('Returned').catch(() => {});
    };
    // Back at the tab while the connection was still down, both events came too early.
    const reconnect = document.getElementById('components-reconnect-modal');
    const reconnected = event => {
        if (event.detail.state === 'hide') back();
    };
    document.addEventListener('visibilitychange', back);
    window.addEventListener('focus', back);
    reconnect?.addEventListener('components-reconnect-state-changed', reconnected);
    return {
        stop() {
            document.removeEventListener('visibilitychange', back);
            window.removeEventListener('focus', back);
            reconnect?.removeEventListener('components-reconnect-state-changed', reconnected);
        }
    };
}
