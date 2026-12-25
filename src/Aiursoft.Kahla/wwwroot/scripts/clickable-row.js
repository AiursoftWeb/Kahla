(() => {
    function bindClickableRows() {
        document.querySelectorAll('.clickable-row[data-href]').forEach(row => {
            if (row.dataset.clickableRowBound === 'true') {
                return;
            }
            row.dataset.clickableRowBound = 'true';
            row.addEventListener('click', event => {
                const target = event.target;
                if (target instanceof Element && !target.matches('a, a *, button, button *')) {
                    const href = row.dataset.href;
                    if (href) {
                        window.location.href = href;
                    }
                }
            });
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', bindClickableRows);
    } else {
        bindClickableRows();
    }
})();
