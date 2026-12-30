// A tab left open overnight: the page draws the day again when the person comes back. No timer.
export function watch(page) {
    const back = () => {
        // A lost connection rejects: the page is then reloaded anyway.
        if (!document.hidden) page.invokeMethodAsync('Returned').catch(() => {});
    };
    document.addEventListener('visibilitychange', back);
    window.addEventListener('focus', back);
    return {
        stop() {
            document.removeEventListener('visibilitychange', back);
            window.removeEventListener('focus', back);
        }
    };
}
