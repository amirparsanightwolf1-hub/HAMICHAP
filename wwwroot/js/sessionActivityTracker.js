const activityEvents = ["pointermove", "pointerdown", "click", "keydown", "input", "wheel"];
const reportIntervalMs = 1000;

export function start(dotNet) {
    const listeners = new AbortController();
    let lastReport = -Infinity;
    let pendingReport;

    function reportActivity() {
        pendingReport = undefined;
        lastReport = performance.now();
        // The circuit may be temporarily disconnected or already disposed.
        void dotNet.invokeMethodAsync("RecordActivity").catch(() => {});
    }

    function onActivity(event) {
        if (!event.isTrusted || pendingReport !== undefined) {
            return;
        }

        const delay = reportIntervalMs - (performance.now() - lastReport);
        if (delay <= 0) {
            reportActivity();
        } else {
            pendingReport = setTimeout(reportActivity, delay);
        }
    }

    for (const event of activityEvents) {
        window.addEventListener(event, onActivity, {
            capture: true,
            passive: true,
            signal: listeners.signal
        });
    }

    return {
        stop() {
            listeners.abort();
            clearTimeout(pendingReport);
        }
    };
}
