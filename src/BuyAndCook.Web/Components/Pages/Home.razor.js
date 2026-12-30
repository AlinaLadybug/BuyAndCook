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

// When the hero appears or disappears, the search field must not jump out of view.
export function keepInView(element) {
    if (element.getBoundingClientRect().top < 0) element.scrollIntoView({ block: 'start' });
}
