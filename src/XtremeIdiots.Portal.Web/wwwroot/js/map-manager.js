// Map Manager - Initialize DataTables with responsive for all tables
$(document).ready(function () {
    // Current Map Rotation Table
    $('.map-rotation-table').each(function () {
        const mapRotationTable = $(this);
        if (!mapRotationTable.find('tbody tr').length) return;
        mapRotationTable.DataTable({
            responsive: {
                details: {
                    type: 'inline',
                    target: 'tr'
                }
            },
            autoWidth: false,
            paging: true,
            pageLength: 25,
            order: [[0, 'asc']],
            columnDefs: [
                { targets: 0, responsivePriority: 2, orderable: true },  // # (sort order)
                { targets: 1, responsivePriority: 1, orderable: true },  // Name - always visible
                { targets: 2, responsivePriority: 4, orderable: false }, // Game Mode
                { targets: 3, responsivePriority: 5, orderable: false }, // Map Files
                { targets: 4, responsivePriority: 3, orderable: false }, // Remote Status
                { targets: 5, responsivePriority: 6, orderable: false }, // Popularity
                { targets: 6, responsivePriority: 7, orderable: false }  // Image
            ]
        });
    });

    // Remote Server Maps Table
    const remoteMapsTable = $('#remoteMapsTable');
    if (remoteMapsTable.length && remoteMapsTable.find('tbody tr').length > 0) {
        remoteMapsTable.DataTable({
            responsive: {
                details: {
                    type: 'inline',
                    target: 'tr'
                }
            },
            autoWidth: false,
            paging: true,
            pageLength: 25,
            order: [[0, 'asc']],
            columnDefs: [
                { targets: 0, responsivePriority: 1, orderable: true },  // Name
                { targets: 1, responsivePriority: 4, orderable: false }, // Path
                { targets: 2, responsivePriority: 3, orderable: false }, // Rotation Status
                { targets: 3, responsivePriority: 5, orderable: false }, // Health
                { targets: 4, responsivePriority: 6, orderable: false }, // Modified
                { targets: 5, responsivePriority: 2, orderable: false }  // Actions
            ]
        });
    }

    // Push Map to Remote - Map Search
    initPushMapSearch();
    $('#checkRotationHealth').on('click', loadRotationHealth);
});

function loadRotationHealth() {
    const manager = document.getElementById('mapManager');
    const url = manager?.dataset.healthUrl;
    const button = document.getElementById('checkRotationHealth');
    if (!url || !button || button.disabled) return;
    button.disabled = true;
    button.textContent = 'Checking files and configuration...';
    $('#rotationHealthStatus').removeClass('text-warning').addClass('text-muted')
        .text('Checking files and configuration. This can take some time; you can use the page while checks run.');
    $('.map-rotation-table.dataTable').each(function () {
        const table = $(this).DataTable();
        $(table.cells(null, 4).nodes()).each(function () {
            if (this.dataset.builtIn !== 'true')
                $(this).empty().append($('<span>', { class: 'badge bg-secondary' }).text('Checking files...'));
        });
        table.rows().invalidate('dom').draw(false);
    });
    $('[data-map-file-group]').empty().append($('<div>', { class: 'text-muted' }).text('Checking files...'));
    $('[data-config-evidence]').removeClass('text-success text-warning').addClass('text-muted').text('Checking configuration...');
    fetch(url, { cache: 'no-store' })
        .then(response => {
            if (!response.ok) throw new Error('Health request failed: ' + response.status);
            return response.json();
        })
        .then(result => {
            if (result.snapshot !== manager.dataset.healthSnapshot) {
                throw new Error('Assignments or playlists changed since this page loaded. Health remains unknown; reload the page to check the current targets.');
            }
            const files = new Map(Object.entries(result.mapFiles).map(([name, verified]) => [name.toLowerCase(), verified]));
            $('.map-rotation-table.dataTable').each(function () {
                const table = $(this).DataTable();
                $(table.cells(null, 4).nodes()).each(function () {
                    if (this.dataset.builtIn === 'true') return;
                    const verified = files.get(this.dataset.mapFileStatus.toLowerCase());
                    $(this).empty().append($('<span>', {
                        class: 'badge ' + (verified === true ? 'bg-success' : verified === false ? 'bg-warning text-dark' : 'bg-secondary')
                    }).text(verified === true ? 'Files verified' : verified === false ? 'Files not verified' : 'File evidence unavailable'));
                });
                table.rows().invalidate('dom').draw(false);
            });
            $('[data-map-file-group]').each(function () {
                const names = JSON.parse(this.dataset.mapFileGroup);
                const incomplete = names.filter(name => files.get(name.toLowerCase()) === false).length;
                const unknown = names.some(name => !files.has(name.toLowerCase())) || this.dataset.metadataAvailable !== 'true';
                const group = $(this).empty();
                if (incomplete) group.append($('<div>', { class: 'text-warning' }).text(incomplete + ' map(s): files not verified'));
                if (unknown) group.append($('<div>', { class: 'text-warning' }).text('File evidence unavailable or incomplete'));
                else if (names.length && !incomplete) group.append($('<div>', { class: 'text-success' })
                    .text(this.dataset.builtIn === 'true' ? 'No custom map files required' : 'Map files verified'));
                else if (!names.length) group.append($('<div>', { class: 'text-muted' }).text('No maps to verify'));
            });
            const assignments = new Map(result.assignments.map(item => [item.mapRotationServerAssignmentId, item]));
            $('[data-config-evidence]').each(function () {
                const evidence = assignments.get(this.dataset.configEvidence);
                $(this).removeClass('text-muted').toggleClass('text-success', evidence?.configurationMatches === true)
                    .toggleClass('text-warning', evidence?.configurationMatches !== true)
                    .text(evidence?.configurationEvidence || 'Configuration evidence unavailable');
            });
            $('#rotationHealthStatus').text(result.assignmentsAvailable
                ? 'Health checks finished. Unavailable evidence remains unknown; configuration matches do not prove the live playlist.'
                : 'Health checks finished with incomplete assignment data. Missing evidence remains unknown.');
        })
        .catch(error => {
            console.warn('Map rotation health unavailable', error);
            $('.map-rotation-table.dataTable').each(function () {
                const table = $(this).DataTable();
                $(table.cells(null, 4).nodes()).each(function () {
                    if (this.dataset.builtIn !== 'true')
                        $(this).empty().append($('<span>', { class: 'badge bg-secondary' }).text('File evidence unavailable'));
                });
                table.rows().invalidate('dom').draw(false);
            });
            $('[data-map-file-group]').empty().append($('<div>', { class: 'text-warning' }).text('File evidence unavailable'));
            $('[data-config-evidence]').removeClass('text-muted text-success').addClass('text-warning').text('Configuration evidence unavailable');
            $('#rotationHealthStatus').removeClass('text-muted').addClass('text-warning')
                .text(error.message.startsWith('Assignments or playlists changed') ? error.message
                    : 'File and configuration evidence could not be loaded. Health remains unknown; use Recheck files and configuration to retry.');
        })
        .finally(() => {
            button.disabled = false;
            button.textContent = 'Recheck files and configuration';
        });
}

function initPushMapSearch() {
    const $input = $('#MapName');
    if ($input.length === 0) return;

    $(document).off('click.pushMapSearch');

    let timer = null;
    const $wrapper = $input.parent();
    $wrapper.css('position', 'relative');

    const $suggestions = $('<div class="map-suggestions list-group position-absolute bg-white shadow" style="z-index:1050; max-height:300px; overflow-y:auto; display:none; width:100%;"></div>');
    $input.after($suggestions);

    function clearSuggestions() {
        $suggestions.hide().empty();
    }

    function search(term) {
        if (!term || term.length < 2) { clearSuggestions(); return; }

        const gameTypeAttr = document.getElementById('pushMapGameType');
        const gt = gameTypeAttr ? gameTypeAttr.value : '';
        const url = '/MapSearch/Maps?term=' + encodeURIComponent(term) + (gt ? '&gameType=' + encodeURIComponent(gt) : '');

        fetch(url)
            .then(r => r.json())
            .then(results => {
                $suggestions.empty();
                if (!Array.isArray(results) || results.length === 0) { clearSuggestions(); return; }

                results.forEach(r => {
                    const $item = $('<button type="button" class="list-group-item list-group-item-action py-2 px-3 d-flex align-items-center" role="option"></button>');
                    $item.append($('<img>').attr('src', r.imageUrl || '/images/noimage.jpg').css({ width: '40px', height: '28px', objectFit: 'cover', borderRadius: '3px' }).addClass('me-2'));
                    $item.append($('<span>').text(r.text));
                    $item.on('click', function () {
                        $input.val(r.text);
                        clearSuggestions();
                    });
                    $suggestions.append($item);
                });

                if ($suggestions.children().length > 0) {
                    $suggestions.show();
                } else {
                    clearSuggestions();
                }
            })
            .catch(() => clearSuggestions());
    }

    $input.on('input', function () {
        clearTimeout(timer);
        const term = $(this).val().trim();
        timer = setTimeout(() => search(term), 300);
    });

    $input.on('keydown', function (e) {
        if (!$suggestions.is(':visible')) return;
        const $items = $suggestions.find('.list-group-item');
        if ($items.length === 0) return;
        let idx = $items.index($items.filter('.active'));
        if (e.key === 'ArrowDown') { e.preventDefault(); idx = (idx + 1) % $items.length; }
        else if (e.key === 'ArrowUp') { e.preventDefault(); idx = (idx <= 0 ? $items.length - 1 : idx - 1); }
        else if (e.key === 'Enter') { e.preventDefault(); if (idx >= 0) $items.eq(idx).click(); return; }
        else if (e.key === 'Escape') { clearSuggestions(); return; }
        else return;
        $items.removeClass('active');
        $items.eq(idx).addClass('active')[0].scrollIntoView({ block: 'nearest' });
    });

    $(document).on('click.pushMapSearch', function (e) {
        if (!$(e.target).closest('#MapName').length && !$(e.target).closest('.map-suggestions').length) {
            clearSuggestions();
        }
    });
}
