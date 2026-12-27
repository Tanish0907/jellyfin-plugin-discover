const id = '5b0c7d0e-7a43-4f0c-9a52-3f6f0d1c8e27';
const text = ['JackettUrl', 'QbitUrl', 'QbitUsername', 'QbitDownloadPath', 'LocalDownloadPath', 'MoviesPath', 'ShowsPath'];
const secret = ['JackettApiKey', 'QbitPassword'];

export default function (page) {
    const $ = n => page.querySelector('#' + n);
    page.addEventListener('viewshow', async () => {
        const c = await ApiClient.getPluginConfiguration(id);
        text.forEach(n => { $(n).value = c[n] || ''; });
        secret.forEach(n => { $(n).value = ''; $(n).placeholder = c[n] ? 'Saved' : 'Not set'; });
        $('AutoImport').checked = c.AutoImport;
        $('dscTest').replaceChildren();
    });
    $('dscSettings').addEventListener('submit', async e => {
        e.preventDefault();
        const out = $('dscTest');
        out.textContent = 'Saving and testing…';
        try {
            const c = await ApiClient.getPluginConfiguration(id);
            text.forEach(n => { c[n] = $(n).value.trim(); });
            secret.forEach(n => { if ($(n).value) c[n] = $(n).value.trim(); });
            c.AutoImport = $('AutoImport').checked;
            await ApiClient.updatePluginConfiguration(id, c);
            secret.forEach(n => { if ($(n).value) $(n).placeholder = 'Saved'; $(n).value = ''; });
            const r = await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('DiscoverPlugin/Test'), dataType: 'json' });
            out.replaceChildren(...[['Jackett', r.Jackett], ['qBittorrent', r.Qbit], ['Folders', r.Folders]].map(([n, v]) => {
                const d = document.createElement('div');
                d.textContent = `${v.Ok ? '✓' : '✗'} ${n}: ${v.Message}`;
                d.style.color = v.Ok ? '#7ddc9a' : '#ffb257';
                return d;
            }));
        } catch (_) { out.textContent = "The settings couldn't be saved. Try again."; }
    });
}
