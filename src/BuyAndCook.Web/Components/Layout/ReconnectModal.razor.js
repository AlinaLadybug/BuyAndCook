// Set up event handlers
const reconnectModal = document.getElementById("components-reconnect-modal");
reconnectModal.addEventListener("components-reconnect-state-changed", handleReconnectStateChanged);

const retryButton = document.getElementById("components-reconnect-button");
retryButton.addEventListener("click", retry);

const resumeButton = document.getElementById("components-resume-button");
resumeButton.addEventListener("click", resume);

// Screen readers hear each state once: the countdown changes only the visible text.
const announcement = document.getElementById("components-reconnect-announcement");
let announced = "";
new MutationObserver(announceState).observe(reconnectModal, { attributeFilter: ["class"] });

function announceState() {
    const message = [...reconnectModal.querySelectorAll("p:not([role])")].find(p => p.offsetParent);
    const text = message ? message.dataset.announce ?? message.textContent.trim() : "";
    if (text === announced) {
        return;
    }
    announced = text;
    // The dialog has only just appeared: a live region filled at once may be skipped.
    setTimeout(() => announcement.textContent = text, 100);
    // Closed with Escape it is a card beside the page: the reader keeps their place.
    if (reconnectModal.open) {
        [retryButton, resumeButton].find(button => button.offsetParent)?.focus();
    }
}

// The framework shows the error bar by its style. The bar is redrawn with the layout, so the body is watched.
let errorShown = false;
new MutationObserver(records => records.forEach(record => handleErrorBar(record.target)))
    .observe(document.body, { subtree: true, attributeFilter: ["style"] });

function handleErrorBar(bar) {
    if (bar.id !== "blazor-error-ui" || errorShown === (bar.style.display === "block")) {
        return;
    }
    errorShown = !errorShown;
    if (!errorShown) {
        return;
    }
    // A panel would cover the bar. While reconnecting, the circuit can still come back with the panel.
    if (!reconnectModal.classList.contains("components-reconnect-show")) {
        document.querySelectorAll("dialog.ui-panel[open], dialog.ui-modal[open]").forEach(panel => panel.close());
    }
    // A live region revealed by display may not be read: write the text again once it is shown.
    const message = bar.querySelector("p");
    const text = message.textContent;
    message.textContent = "";
    setTimeout(() => message.textContent = text, 100);
}

function handleReconnectStateChanged(event) {
    if (event.detail.state === "show") {
        reconnectModal.showModal();
    } else if (event.detail.state === "hide") {
        reconnectModal.close();
        // A failed attempt may have shown the error bar, and the page works again.
        document.getElementById("blazor-error-ui")?.style.setProperty("display", "none");
    } else if (event.detail.state === "failed") {
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    } else if (event.detail.state === "rejected") {
        location.reload();
    }
}

async function retry() {
    document.removeEventListener("visibilitychange", retryWhenDocumentBecomesVisible);

    try {
        // Reconnect will asynchronously return:
        // - true to mean success
        // - false to mean we reached the server, but it rejected the connection (e.g., unknown circuit ID)
        // - exception to mean we didn't reach the server (this can be sync or async)
        const successful = await Blazor.reconnect();
        if (!successful) {
            // We have been able to reach the server, but the circuit is no longer available.
            // We'll reload the page so the user can continue using the app as quickly as possible.
            const resumeSuccessful = await Blazor.resumeCircuit();
            if (!resumeSuccessful) {
                location.reload();
            } else {
                reconnectModal.close();
            }
        }
    } catch (err) {
        // We got an exception, server is currently unavailable
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    }
}

async function resume() {
    try {
        const successful = await Blazor.resumeCircuit();
        if (!successful) {
            location.reload();
        }
    } catch {
        reconnectModal.classList.replace("components-reconnect-paused", "components-reconnect-resume-failed");
    }
}

async function retryWhenDocumentBecomesVisible() {
    if (document.visibilityState === "visible") {
        await retry();
    }
}
