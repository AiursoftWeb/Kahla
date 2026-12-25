(function () {
    'use strict';

    const RETURN_HASH_KEY = 'kahla_return_hash';

    function restoreHashIfSaved() {
        if (!window.location.hash) {
            const saved = window.sessionStorage.getItem(RETURN_HASH_KEY);
            if (saved && saved.startsWith('#/')) {
                window.sessionStorage.removeItem(RETURN_HASH_KEY);
                window.location.replace('/app' + saved);
                return;
            }
            window.location.replace('/app#/conversations');
        }
    }

    function getCurrentRoute() {
        const hash = window.location.hash || '#/conversations';
        if (hash.startsWith('#/about')) {
            return 'about';
        }
        return 'conversations';
    }

    function renderRoute() {
        const route = getCurrentRoute();
        const conversationsView = document.getElementById('view-conversations');
        const aboutView = document.getElementById('view-about');

        if (conversationsView) {
            conversationsView.hidden = route !== 'conversations';
        }
        if (aboutView) {
            aboutView.hidden = route !== 'about';
        }

        document.querySelectorAll('.kahla-nav-link').forEach(function (link) {
            const target = link.getAttribute('data-route');
            link.classList.toggle('is-active', target === route);
        });
    }

    async function loadSession() {
        const response = await fetch('/api/session/me', {
            credentials: 'same-origin',
            headers: { 'Accept': 'application/json' }
        });

        if (response.status === 401) {
            if (window.location.hash && window.location.hash.startsWith('#/')) {
                window.sessionStorage.setItem(RETURN_HASH_KEY, window.location.hash);
            }
            window.location.assign('/Account/Login?ReturnUrl=' + encodeURIComponent('/app'));
            return;
        }

        if (!response.ok) {
            throw new Error('Failed to load session: HTTP ' + response.status);
        }

        const session = await response.json();
        const projectName = session.projectName || 'Aiursoft Kahla';

        document.title = projectName;
        const projectNameEl = document.getElementById('kahla-project-name');
        const aboutProjectEl = document.getElementById('about-project-name');
        const userNameEl = document.getElementById('kahla-user-name');
        const userEmailEl = document.getElementById('kahla-user-email');
        const avatarEl = document.getElementById('kahla-user-avatar');
        const authProviderEl = document.getElementById('about-auth-provider');
        const adminSectionEl = document.getElementById('about-admin-section');

        if (projectNameEl) projectNameEl.textContent = projectName;
        if (aboutProjectEl) aboutProjectEl.textContent = projectName;
        if (userNameEl) userNameEl.textContent = session.displayName || session.userName || '';
        if (userEmailEl) userEmailEl.textContent = session.email || '';
        if (avatarEl && session.avatarUrl) avatarEl.setAttribute('src', session.avatarUrl);
        if (authProviderEl) authProviderEl.textContent = session.authProvider || 'Local';
        if (adminSectionEl) adminSectionEl.hidden = !session.canAccessAdmin;
    }

    restoreHashIfSaved();
    renderRoute();
    window.addEventListener('hashchange', renderRoute);
    loadSession().catch(function (err) {
        console.error(err);
    });
})();
