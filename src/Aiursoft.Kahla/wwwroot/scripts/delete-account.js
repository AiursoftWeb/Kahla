(() => {
    function initDeleteAccountCountdown() {
        const btn = document.getElementById('delete-btn');
        const countdownSpan = document.getElementById('countdown');
        const btnText = document.getElementById('btn-text');
        if (!btn || !countdownSpan || !btnText) {
            return;
        }

        let timeLeft = Number.parseInt(countdownSpan.textContent || '10', 10);
        if (Number.isNaN(timeLeft) || timeLeft <= 0) {
            timeLeft = 10;
        }

        const timer = setInterval(() => {
            timeLeft--;
            if (timeLeft <= 0) {
                clearInterval(timer);
                btn.removeAttribute('disabled');
                countdownSpan.parentElement.innerHTML = btnText.innerHTML;
            } else {
                countdownSpan.textContent = String(timeLeft);
            }
        }, 1000);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initDeleteAccountCountdown);
    } else {
        initDeleteAccountCountdown();
    }
})();
