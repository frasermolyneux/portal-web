// Voice client listing (server-side DataTable)
$(document).ready(function () {
    const tableEl = $('#dataTable');
    const profileUrl = tableEl.data('profile-url');

    function renderDate(data, type) {
        if (!data || type !== 'display') return data || '';
        return $('<span>')
            .attr('title', portalDate.formatDateTime(data))
            .text(portalDate.formatRelativeTime(data))[0].outerHTML;
    }

    const table = tableEl.DataTable({
        processing: true,
        serverSide: true,
        searchDelay: 800,
        stateSave: true,
        responsive: { details: { type: 'inline', target: 'tr' } },
        autoWidth: false,
        order: [[4, 'desc']],
        ajax: {
            url: tableEl.data('source'),
            dataSrc: 'data',
            contentType: 'application/json',
            type: 'POST',
            data: function (d) { return JSON.stringify(d); },
            beforeSend: function (xhr) {
                const token = document.querySelector('input[name="__RequestVerificationToken"]');
                if (token) xhr.setRequestHeader('RequestVerificationToken', token.value);
            }
        },
        columns: [
            {
                data: 'nickname', name: 'nickname', responsivePriority: 1,
                render: function (data, type, row) {
                    if (type !== 'display') return data;
                    return $('<a>')
                        .attr('href', profileUrl + '/' + encodeURIComponent(row.voiceIdentityId))
                        .text(data || '(no nickname)')[0].outerHTML;
                }
            },
            {
                data: 'countryName', name: 'country', orderable: false, responsivePriority: 3,
                render: function (data, type, row) {
                    if (type !== 'display') return data || '';
                    const code = /^[a-z]{2}$/i.test(row.countryCode || '') ? row.countryCode.toLowerCase() : 'unknown';
                    const name = data || 'Unknown';
                    const flag = $('<img>').attr({ src: '/images/flags/' + code + '.png', alt: '' })[0].outerHTML;
                    return flag + ' ' + $('<span>').text(name)[0].outerHTML;
                }
            },
            { data: 'sessionCount', name: 'sessions', orderable: false, responsivePriority: 4 },
            { data: 'firstSeenUtc', name: 'firstSeen', responsivePriority: 5, render: renderDate },
            { data: 'lastSeenUtc', name: 'lastSeen', responsivePriority: 2, render: renderDate }
        ],
        language: { emptyTable: 'No voice clients have been observed' }
    });

    table.on('init.dt', function () {
        window.PortalDataTableUi?.relocateSearch({
            filtersContainerId: 'voiceProfilesFilters',
            placeholder: 'Search nickname or unique ID...',
            inputId: 'voiceProfilesSearch'
        });
        window.PortalDataTableUi?.attachPageJump(table, { label: 'Page' });
    });

    $('#resetFilters').on('click', function () {
        $('#voiceProfilesSearch').val('');
        table.search('').order([[4, 'desc']]).draw();
    });
});
