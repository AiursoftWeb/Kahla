(() => {
    function initTooltips() {
        const tooltipTriggerList = [].slice.call(document.querySelectorAll('[data-bs-toggle="tooltip"]'));
        tooltipTriggerList.map(tooltipTriggerEl => new bootstrap.Tooltip(tooltipTriggerEl));
    }

    if (document.readyState === 'complete') {
        initTooltips();
    } else {
        window.addEventListener('load', initTooltips);
    }
})();
