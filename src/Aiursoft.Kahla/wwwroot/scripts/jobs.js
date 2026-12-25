(() => {
    function calculateProgress(elapsedSeconds) {
        const x = elapsedSeconds;
        const k = 5;
        const y = 100 * (x - k * Math.sqrt(x)) / (x - k * k);
        return Math.max(0, Math.min(99.9, y));
    }

    function updateProgressBars() {
        const now = new Date();
        document.querySelectorAll('.progress-bar[data-started-at]').forEach(progressBar => {
            const startedAt = new Date(progressBar.getAttribute('data-started-at'));
            const elapsedSeconds = (now - startedAt) / 1000;
            const progress = calculateProgress(elapsedSeconds);
            progressBar.style.width = `${progress}%`;
        });
    }

    function startJobsMonitor() {
        updateProgressBars();
        setInterval(updateProgressBars, 500);
        setTimeout(() => {
            window.location.reload();
        }, 5000);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', startJobsMonitor);
    } else {
        startJobsMonitor();
    }
})();
