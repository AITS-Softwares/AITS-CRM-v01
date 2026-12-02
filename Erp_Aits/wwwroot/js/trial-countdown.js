(() => {
    const start = performance.now();
    const clocks = Array.from(document.querySelectorAll("[data-trial-countdown]")).map(element => ({
        element, expiry: Number(element.dataset.expiresMs), checked: Number(element.dataset.checkedMs)
    }));
    if (!clocks.length) return;
    const pad = number => String(number).padStart(2, "0");
    function tick() {
        for (const clock of clocks) {
            if (!Number.isFinite(clock.expiry) || !Number.isFinite(clock.checked)) continue;
            const seconds = Math.max(0, Math.ceil((clock.expiry - clock.checked - (performance.now() - start)) / 1000));
            const expired = seconds === 0;
            const urgent = !expired && seconds <= 3 * 86400;
            const days = Math.ceil(seconds / 86400);
            clock.element.querySelector("[data-trial-time]").textContent = expired ? "Trial expired" : urgent
                ? `${Math.floor(seconds / 86400)}d ${pad(Math.floor(seconds / 3600) % 24)}h ${pad(Math.floor(seconds / 60) % 60)}m ${pad(seconds % 60)}s` : String(days);
            clock.element.querySelector("[data-trial-time-unit]").textContent = expired ? "" : urgent ? "left to upgrade" : days === 1 ? "day left" : "days left";
            const container = clock.element.closest("[data-trial-countdown-container]");
            if (container) container.dataset.countdownActive = String(urgent || expired);
            const reminder = clock.element.closest("[data-trial-reminder]");
            if (reminder) {
                reminder.dataset.trialUrgent = String(urgent);
                reminder.dataset.trialExpired = String(expired);
                const message = reminder.querySelector("[data-trial-reminder-message]");
                if (message) message.textContent = expired ? message.dataset.expiredText : urgent ? message.dataset.urgentText : message.dataset.normalText;
                reminder.querySelectorAll("[data-trial-upgrade]").forEach(link => link.hidden = !(urgent || expired));
            }
        }
    }
    tick();
    window.setInterval(tick, 1000);
    document.addEventListener("visibilitychange", tick);
})();
