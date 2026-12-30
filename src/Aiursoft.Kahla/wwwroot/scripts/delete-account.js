(() => {
    async function clearLocalKahlaCaches() {
        try {
            if (typeof indexedDB !== 'undefined') {
                const namesToDelete = new Set(['kahla-offline-v1']);
                if (typeof indexedDB.databases === 'function') {
                    const dbs = await indexedDB.databases();
                    for (const db of dbs) {
                        if (db && typeof db.name === 'string' && db.name.startsWith('kahla-offline-')) {
                            namesToDelete.add(db.name);
                        }
                    }
                }
                await Promise.all(Array.from(namesToDelete).map((name) => new Promise((resolve) => {
                    try {
                        const req = indexedDB.deleteDatabase(name);
                        req.onsuccess = () => resolve();
                        req.onerror = () => resolve();
                        req.onblocked = () => resolve();
                    } catch {
                        resolve();
                    }
                })));
            }
        } catch {
            // Ignore IndexedDB cleanup errors.
        }

        try {
            if (typeof caches !== 'undefined') {
                const keys = await caches.keys();
                await Promise.all(
                    keys
                        .filter((k) => k.startsWith('kahla-app-shell-'))
                        .map((k) => caches.delete(k))
                );
            }
        } catch {
            // Ignore CacheStorage cleanup errors.
        }
    }

    function initDeleteAccountCountdown() {
        const form = document.getElementById('delete-form');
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

        if (form) {
            let clearing = false;
            form.addEventListener('submit', (event) => {
                if (clearing) {
                    return;
                }
                clearing = true;
                event.preventDefault();
                clearLocalKahlaCaches().finally(() => form.submit());
            });
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initDeleteAccountCountdown);
    } else {
        initDeleteAccountCountdown();
    }
})();
