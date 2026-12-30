// Scrolls only as far as needed, and keeps clear of the tab bar (scroll-padding in ui.css).
export function show() {
    document.querySelector('[data-testid="silpo-message"]')?.scrollIntoView({ block: 'nearest' });
}
