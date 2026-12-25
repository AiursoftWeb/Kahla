(() => {
    function bindAutoSubmit() {
        document.querySelectorAll('[data-auto-submit="true"]').forEach(field => {
            if (field.dataset.autoSubmitBound === 'true') {
                return;
            }
            field.dataset.autoSubmitBound = 'true';
            field.addEventListener('change', () => {
                if (field.form) {
                    field.form.submit();
                }
            });
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', bindAutoSubmit);
    } else {
        bindAutoSubmit();
    }
})();
