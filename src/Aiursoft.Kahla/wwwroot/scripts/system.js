(() => {
    function initSystemRestart() {
        const restartButton = document.querySelector('#restartConfirmModal .btn-restart');
        if (!restartButton) {
            return;
        }

        const restartingText = restartButton.dataset.restartingText || 'Restarting...';
        const reloadingText = restartButton.dataset.reloadingText || 'Reloading page...';

        function startTimer(duration, displayElement) {
            let timer = duration;
            displayElement.textContent = `${restartingText} (${timer}s)`;
            const interval = setInterval(() => {
                timer--;
                displayElement.textContent = `${restartingText} (${timer}s)`;
                if (timer <= 0) {
                    clearInterval(interval);
                    displayElement.textContent = reloadingText;
                }
            }, 1000);
        }

        restartButton.addEventListener('click', () => {
            fetch('/System/Shutdown', {
                method: 'POST'
            }).catch(error => console.error('Error sending shutdown request:', error));

            restartButton.disabled = true;
            const cancelButton = document.querySelector('#restartConfirmModal .btn-secondary');
            if (cancelButton) {
                cancelButton.disabled = true;
            }
            startTimer(10, restartButton);
            setTimeout(() => {
                window.location.reload();
            }, 10000);
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initSystemRestart);
    } else {
        initSystemRestart();
    }
})();
