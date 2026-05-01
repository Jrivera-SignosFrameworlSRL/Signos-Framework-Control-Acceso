/**
 * site.js — SenseFace global scripts
 * Responsabilidades:
 *   1. Conectar SignalR y exponer window.sfHub para que cada vista lo reutilice.
 *   2. Actualizar el badge de estado en el navbar.
 *   3. Helpers sfShowProgress / sfHideProgress para el modal de sincronización.
 */

(function () {
    'use strict';

    // ── SignalR ───────────────────────────────────────────────────────────────

    var connection = new signalR.HubConnectionBuilder()
        .withUrl('/hubs/attendance')
        .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
        .configureLogging(signalR.LogLevel.Warning)
        .build();

    // Exponer globalmente para que las vistas individuales suscriban eventos
    window.sfHub = connection;

    var $badge = $('#signalr-badge');

    function setBadge(state) {
        $badge.removeClass('bg-secondary bg-success bg-danger bg-warning');
        if (state === 'connected') {
            $badge.addClass('bg-success').html('<i class="bi bi-circle-fill me-1" style="font-size:.6rem"></i>Conectado');
        } else if (state === 'reconnecting') {
            $badge.addClass('bg-warning text-dark').html('<i class="bi bi-arrow-repeat me-1"></i>Reconectando...');
        } else {
            $badge.addClass('bg-danger').html('<i class="bi bi-circle-fill me-1" style="font-size:.6rem"></i>Desconectado');
        }
    }

    connection.onreconnecting(function () { setBadge('reconnecting'); });
    connection.onreconnected(function ()  { setBadge('connected'); });
    connection.onclose(function ()        { setBadge('disconnected'); });

    function startConnection() {
        connection.start()
            .then(function () { setBadge('connected'); })
            .catch(function (err) {
                setBadge('disconnected');
                console.warn('SignalR connection failed, retrying in 5s...', err);
                setTimeout(startConnection, 5000);
            });
    }

    startConnection();

    // ── Progress Modal helpers ────────────────────────────────────────────────

    var _progressModal = null;

    function getProgressModal() {
        if (!_progressModal) {
            var el = document.getElementById('progressModal');
            if (el) _progressModal = new bootstrap.Modal(el);
        }
        return _progressModal;
    }

    window.sfShowProgress = function (msg) {
        var m = getProgressModal();
        if (!m) return;
        var msgEl = document.getElementById('progress-msg');
        if (msgEl) msgEl.textContent = msg || 'Procesando...';
        m.show();
    };

    window.sfHideProgress = function () {
        var m = getProgressModal();
        if (m) m.hide();
    };

    // ── Toast helper (opcional) ───────────────────────────────────────────────

    window.sfToast = function (msg, type) {
        type = type || 'success';
        var id = 'toast-' + Date.now();
        var html =
            '<div id="' + id + '" class="toast align-items-center text-bg-' + type +
            ' border-0 position-fixed bottom-0 end-0 m-3" role="alert" aria-live="assertive">' +
            '<div class="d-flex">' +
            '<div class="toast-body">' + msg + '</div>' +
            '<button type="button" class="btn-close btn-close-white me-2 m-auto" data-bs-dismiss="toast"></button>' +
            '</div></div>';
        $('body').append(html);
        var t = new bootstrap.Toast(document.getElementById(id), { delay: 3500 });
        t.show();
        document.getElementById(id).addEventListener('hidden.bs.toast', function () {
            this.remove();
        });
    };

})();
