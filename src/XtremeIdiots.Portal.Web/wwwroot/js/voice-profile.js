document.addEventListener('click', function (e) {
    const button = e.target.closest('[data-copy-target]');
    const source = button && document.getElementById(button.getAttribute('data-copy-target'));
    if (source && navigator.clipboard) {
        navigator.clipboard.writeText(source.textContent).then(function () {
            window.toastr?.success('Copied to clipboard');
        }).catch(function () {
            window.toastr?.error('Could not copy to clipboard');
        });
    }
});
