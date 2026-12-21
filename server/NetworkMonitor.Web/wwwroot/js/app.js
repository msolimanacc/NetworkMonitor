/* NetworkMonitor Admin Console — Shared Client Behaviors
 * CSP-compliant ('self'), zero inline handlers.
 */
(function () {
    'use strict';

    // -------------------------------------------------------------------------
    // Mobile Sidebar Drawer
    // -------------------------------------------------------------------------
    const sidebar = document.getElementById('nm-sidebar');
    const backdrop = document.getElementById('nm-sidebar-backdrop');
    const toggleBtn = document.getElementById('nm-menu-toggle');
    const closeBtn = document.getElementById('nm-sidebar-close');

    function setSidebarOpen(open) {
        if (!sidebar || !backdrop || !toggleBtn) return;
        sidebar.classList.toggle('is-open', open);
        backdrop.classList.toggle('is-open', open);
        toggleBtn.setAttribute('aria-expanded', open ? 'true' : 'false');
        if (open) {
            (closeBtn || sidebar.querySelector('a, button'))?.focus();
        } else {
            toggleBtn.focus();
        }
    }

    if (toggleBtn && sidebar && backdrop) {
        toggleBtn.addEventListener('click', function () {
            setSidebarOpen(!sidebar.classList.contains('is-open'));
        });
        backdrop.addEventListener('click', function () {
            setSidebarOpen(false);
        });
        if (closeBtn) {
            closeBtn.addEventListener('click', function () {
                setSidebarOpen(false);
            });
        }
        document.addEventListener('keydown', function (ev) {
            if (ev.key === 'Escape' && sidebar.classList.contains('is-open')) {
                setSidebarOpen(false);
            }
        });
    }

    // -------------------------------------------------------------------------
    // Dismissible Alerts
    // -------------------------------------------------------------------------
    document.addEventListener('click', function (ev) {
        const btn = ev.target && ev.target.closest ? ev.target.closest('[data-nm-dismiss]') : null;
        if (!btn) return;
        const container = btn.closest('.nm-alert');
        if (container) container.remove();
    });

    // -------------------------------------------------------------------------
    // Accessible Native Confirmation Dialog for Destructive Forms
    // -------------------------------------------------------------------------
    const confirmDialog = document.getElementById('nm-confirm-dialog');
    const confirmMsgEl = document.getElementById('nm-confirm-message');
    const confirmOkBtn = document.getElementById('nm-confirm-ok');
    const confirmCancelBtn = document.getElementById('nm-confirm-cancel');
    let pendingForm = null;

    if (confirmDialog && confirmOkBtn && confirmCancelBtn) {
        confirmCancelBtn.addEventListener('click', function () {
            pendingForm = null;
            if (typeof confirmDialog.close === 'function') confirmDialog.close('cancel');
        });
        confirmOkBtn.addEventListener('click', function () {
            const form = pendingForm;
            pendingForm = null;
            if (typeof confirmDialog.close === 'function') confirmDialog.close('confirm');
            if (form) {
                form.dataset.nmConfirmed = 'true';
                if (typeof form.requestSubmit === 'function') {
                    form.requestSubmit();
                } else {
                    form.submit();
                }
            }
        });
        confirmDialog.addEventListener('cancel', function () {
            pendingForm = null;
        });
    }

    document.addEventListener('submit', function (ev) {
        const form = ev.target;
        if (!form || !form.getAttribute) return;
        const msg = form.getAttribute('data-confirm');
        if (!msg) return;
        if (form.dataset.nmConfirmed === 'true') {
            delete form.dataset.nmConfirmed;
            return;
        }

        if (confirmDialog && confirmMsgEl && typeof confirmDialog.showModal === 'function') {
            ev.preventDefault();
            pendingForm = form;
            confirmMsgEl.textContent = msg;
            confirmDialog.showModal();
            confirmCancelBtn?.focus();
            return;
        }

        if (!window.confirm(msg)) {
            ev.preventDefault();
        }
    });

    // -------------------------------------------------------------------------
    // Copy-to-Clipboard Buttons
    // -------------------------------------------------------------------------
    function copyText(text) {
        if (navigator.clipboard && window.isSecureContext) {
            return navigator.clipboard.writeText(text);
        }
        return new Promise(function (resolve, reject) {
            try {
                const ta = document.createElement('textarea');
                ta.value = text;
                ta.setAttribute('readonly', '');
                ta.style.position = 'fixed';
                ta.style.opacity = '0';
                document.body.appendChild(ta);
                ta.select();
                const ok = document.execCommand('copy');
                document.body.removeChild(ta);
                ok ? resolve() : reject(new Error('copy failed'));
            } catch (err) {
                reject(err);
            }
        });
    }

    document.addEventListener('click', function (ev) {
        const btn = ev.target && ev.target.closest ? ev.target.closest('[data-copy-text], [data-copy-target]') : null;
        if (!btn) return;
        let text = btn.getAttribute('data-copy-text');
        if (!text) {
            const targetId = btn.getAttribute('data-copy-target');
            const targetEl = targetId ? document.getElementById(targetId) : null;
            text = targetEl ? (targetEl.value || targetEl.textContent || '') : '';
        }
        if (!text) return;

        const original = btn.textContent;
        copyText(text.trim()).then(function () {
            btn.textContent = 'Copied';
            btn.setAttribute('data-copied', 'true');
            setTimeout(function () {
                btn.textContent = original;
                btn.removeAttribute('data-copied');
            }, 1800);
        }).catch(function () {
            btn.textContent = 'Copy Failed';
            setTimeout(function () {
                btn.textContent = original;
            }, 1800);
        });
    });
})();
