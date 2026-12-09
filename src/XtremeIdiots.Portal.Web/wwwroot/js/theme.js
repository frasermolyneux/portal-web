(function () {
    'use strict';

    var key = 'portal-theme';
    var media = window.matchMedia('(prefers-color-scheme: dark)');
    var preference = 'system';
    try {
        var stored = window.localStorage.getItem(key);
        if (stored === 'light' || stored === 'dark') preference = stored;
    } catch (error) {
        // Storage can be unavailable in private or embedded contexts.
    }

    function apply() {
        var theme = preference === 'system' ? (media.matches ? 'dark' : 'light') : preference;
        document.documentElement.setAttribute('data-bs-theme', theme);
        document.dispatchEvent(new CustomEvent('portal:themechange', { detail: { theme: theme } }));
    }

    function syncCharts() {
        if (!window.Chart) return;
        var styles = getComputedStyle(document.documentElement);
        Chart.defaults.color = styles.getPropertyValue('--xi-chart-text').trim();
        Chart.defaults.borderColor = styles.getPropertyValue('--xi-chart-grid').trim();
        Object.values(Chart.instances).forEach(function (chart) { chart.update('none'); });
    }

    apply();
    media.addEventListener('change', function () {
        if (preference === 'system') apply();
    });
    document.addEventListener('portal:themechange', syncCharts);
    document.addEventListener('DOMContentLoaded', function () {
        document.querySelectorAll('[data-theme-picker]').forEach(function (picker) {
            picker.value = preference;
            picker.addEventListener('change', function () {
                preference = picker.value;
                try {
                    if (preference === 'system') window.localStorage.removeItem(key);
                    else window.localStorage.setItem(key, preference);
                } catch (error) {
                    // The current selection remains active for this page.
                }
                document.querySelectorAll('[data-theme-picker]').forEach(function (other) { other.value = preference; });
                apply();
            });
        });
        syncCharts();
    });
})();
