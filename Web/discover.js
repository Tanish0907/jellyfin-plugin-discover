const h = (tag, props, ...kids) => {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
        if (v === undefined || v === null || v === false) continue;
        if (k === 'class') el.className = v;
        else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
        else el.setAttribute(k, v === true ? '' : v);
    }
    el.append(...kids.flat().filter(x => x !== null && x !== undefined && x !== false));
    return el;
};
const icon = n => h('span', { class: 'material-icons ' + n, 'aria-hidden': 'true' });
const size = b => !b ? '–' : b >= 1e12 ? (b / 1e12).toFixed(2) + ' TB' : b >= 1e9 ? (b / 1e9).toFixed(1) + ' GB' : Math.round(b / 1e6) + ' MB';
const age = d => { if (!d) return null; const n = Math.max(0, Math.floor((Date.now() - new Date(d)) / 864e5)); return n < 1 ? 'today' : n < 60 ? n + (n === 1 ? ' day' : ' days') : n < 730 ? Math.round(n / 30) + ' months' : Math.round(n / 365) + ' years'; };
const eta = s => s >= 8640000 || s < 0 ? null : s < 90 ? 'under 2 min left' : s < 5400 ? Math.round(s / 60) + ' min left' : Math.round(s / 3600) + ' h left';
const url = (p, q) => ApiClient.getUrl('DiscoverPlugin/' + p, q);
const call = async (type, path, body, query) => {
    try {
        return await ApiClient.ajax({ type, url: url(path, query), data: body ? JSON.stringify(body) : undefined, contentType: 'application/json', dataType: type === 'GET' || path === 'Search' || path === 'Add' || path.startsWith('Watch/') ? 'json' : undefined });
    } catch (e) {
        let m = 'Something went wrong. Try again.';
        try { const j = await e.json(); m = j.Message || m; } catch (_) { /* no details sent */ }
        throw new Error(m);
    }
};

export default function (page) {
    const $ = id => page.querySelector('#' + id);
    const view = $('dscView'), back = $('dscBack');
    let kind = 'movie', turn = 0, timer = null, lastTitles = null, dlTimer = null;
    const stop = () => { turn++; clearTimeout(timer); };
    const show = (...n) => view.replaceChildren(...n);
    const backdrop = u => { back.classList.remove('on'); if (!u) return; const i = new Image(); const t = turn; i.onload = () => { if (t !== turn) return; back.style.backgroundImage = `url("${u}")`; back.classList.add('on'); }; i.src = u; };
    const poster = (u, name, k) => h('span', { class: 'dsc-art' + (k === 'music' ? ' sq' : '') }, u ? h('img', { src: u, alt: '', loading: 'lazy', onerror: e => e.target.replaceWith(h('span', { class: 'none' }, name)) }) : h('span', { class: 'none' }, name));
    const empty = (ic, ...t) => h('div', { class: 'dsc-empty' }, icon(ic), ...t);
    const bad = m => h('div', { class: 'dsc-note bad', role: 'alert' }, m, /settings/i.test(m) && [' ', h('a', { href: '#/configurationpage?name=DiscoverSettings', style: 'color:inherit' }, 'Open settings')]);

    const isVideo = k => k === 'movie' || k === 'series';
    const nouns = { movie: 'movies', series: 'shows', music: 'albums', book: 'books' };
    const hints = { movie: 'Search for a movie, show, album or book', series: 'Search for a show', music: 'Search for an album, or type Artist - Album', book: 'Search for a book, or type Author - Title' };
    function setKind(k) { $('dscQuery').placeholder = hints[k];  kind = k; page.querySelectorAll('[data-kind]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.kind === k))); }

    // The start screen borrows artwork from the person's own library.
    async function home() {
        stop(); backdrop(null); const t = turn, shelf = h('div', { class: 'dsc-shelf' });
        show(h('div', { class: 'dsc-home' }, h('h1', null, 'Find something to watch, hear or read'), h('p', null, 'Search for a film, show, album or book and pick a release. Stream videos straight away, or download anything to your library.')), shelf);
        try {
            const r = await ApiClient.getItems(ApiClient.getCurrentUserId(), { Recursive: true, IncludeItemTypes: 'Movie,Series', ImageTypes: 'Backdrop', SortBy: 'Random', Limit: 1, EnableTotalRecordCount: false });
            const i = r.Items[0];
            if (t === turn && i) backdrop(ApiClient.getScaledImageUrl(i.Id, { type: 'Backdrop', tag: i.BackdropImageTags[0], maxWidth: 1600, quality: 85 }));
        } catch (_) { /* decoration only */ }
        try {
            const l = (await call('GET', 'Downloads')).filter(d => d.Poster).slice(0, 8);
            if (t === turn && l.length) shelf.replaceChildren(h('div', { class: 'dsc-bar' }, h('h2', null, 'Recent downloads')), h('div', { class: 'dsc-grid' }, l.map(d => h('button', { class: 'dsc-card', type: 'button', onclick: downloads }, poster(d.Poster, d.Title, d.Kind), h('span', { class: 'dsc-name' }, d.Title), h('span', { class: 'dsc-sub' }, label(d)[1])))));
        } catch (_) { /* setup problems show when searching */ }
    }

    async function search() {
        const q = $('dscQuery').value.trim();
        if (!q) return home();
        stop(); backdrop(null); const t = turn;
        show(h('div', { class: 'dsc-empty' }, 'Searching…'));
        try {
            const list = await call('GET', 'Titles', null, { query: q, kind });
            if (t !== turn) return;
            lastTitles = list;
            // Books have no catalogue to pick from, so go straight to the releases.
            if (list.length === 1 && list[0].Direct) return detail(list[0]);
            grid();
        } catch (e) { if (t === turn) show(bad(e.message)); }
    }

    function grid() {
        stop(); backdrop(null);
        if (!lastTitles || !lastTitles.length) return show(empty('search_off', `No ${nouns[kind]} found.`, h('br'), 'Check the spelling, or switch to another kind.'));
        show(h('div', { class: 'dsc-grid' }, lastTitles.map(x => {
            const art = x.Direct ? h('span', { class: 'dsc-art' + (x.Kind === 'music' ? ' sq' : '') }, h('span', { class: 'none direct' }, icon('travel_explore'), 'Search releases directly')) : poster(x.Poster, x.Name, x.Kind);
            if (x.LibraryId) art.append(h('span', { class: 'dsc-have' }, icon('check'), 'In library'));
            const sub = [x.Artist, x.Year].filter(Boolean).join(' · ') || (x.Direct ? 'Any release' : 'Year unknown');
            return h('button', { class: 'dsc-card', type: 'button', onclick: () => detail(x) }, art, h('span', { class: 'dsc-name' }, x.Direct ? `“${x.Name}”` : x.Name), h('span', { class: 'dsc-sub' }, sub));
        })));
    }

    const top = () => { window.scrollTo(0, 0); if (page.parentElement) page.parentElement.scrollTop = 0; };

    async function detail(x) {
        stop(); const t = turn; top();
        const info = h('div'), cast = h('div'), rel = h('section', { 'aria-label': 'Releases' });
        const fill = d => {
            const facts = [x.Year, d.Certificate, d.Minutes && (d.Minutes >= 60 ? Math.floor(d.Minutes / 60) + ' h ' + d.Minutes % 60 + ' min' : d.Minutes + ' min'), d.Rating && '★ ' + d.Rating.toFixed(1), (d.Genres || []).join(', ')].filter(Boolean);
            info.replaceChildren(...[
                d.Logo ? h('h1', { style: 'margin:0' }, h('img', { class: 'dsc-logo', src: d.Logo, alt: x.Name })) : h('h1', null, x.Name),
                h('div', { class: 'dsc-facts' }, facts.map(f => h('span', null, String(f)))),
                d.Tagline && h('p', { class: 'dsc-tag' }, d.Tagline),
                h('p', { class: 'dsc-over' }, d.Overview || x.Overview || 'No description yet.'),
                x.LibraryId && h('a', { class: 'dsc-btn', href: '#/details?id=' + x.LibraryId }, icon('play_arrow'), 'Open in library')
            ].filter(Boolean));
            if (d.Cast && d.Cast.length) cast.replaceChildren(h('div', { class: 'dsc-cast', tabindex: '0', 'aria-label': 'Cast' }, d.Cast.map(p => h('div', null, p.Photo ? h('img', { class: 'ph', src: p.Photo, alt: '', loading: 'lazy' }) : h('span', { class: 'ph' }), h('strong', null, p.Name), p.Role && h('div', { class: 'dsc-sub' }, p.Role)))));
        };
        const toList = () => x.Back ? x.Back() : lastTitles && !(lastTitles.length === 1 && lastTitles[0].Direct) ? grid() : home();
        if (!isVideo(x.Kind)) {
            info.replaceChildren(...[h('h1', null, x.Name), h('div', { class: 'dsc-facts' }, [x.Artist && (x.Kind === 'music' ? x.Artist : 'by ' + x.Artist), x.Year].filter(Boolean).map(f => h('span', null, String(f)))),
                x.Overview && h('p', { class: 'dsc-over' }, x.Overview), x.LibraryId && h('a', { class: 'dsc-btn', href: '#/details?id=' + x.LibraryId }, icon('library_music'), 'Open in library')].filter(Boolean));
            show(h('button', { class: 'dsc-btn bare', type: 'button', onclick: toList }, icon('arrow_back'), 'Back'), h('div', { class: 'dsc-hero' }, poster(x.Poster, x.Name, x.Kind), info), rel);
            return releases(x, rel, t);
        }
        fill({});
        show(h('button', { class: 'dsc-btn bare', type: 'button', onclick: toList }, icon('arrow_back'), x.Back ? 'Back' : 'Back to results'),
            h('div', { class: 'dsc-hero' }, poster(x.Poster, x.Name), info), cast, rel);
        releases(x, rel, t);
        try { const d = await call('GET', 'Details', null, { tmdbId: x.TmdbId, kind: x.Kind }); if (t === turn) { fill(d); backdrop(d.Backdrop); } } catch (_) { /* basic details are already shown */ }
    }

    function releases(x, box, t) {
        const series = x.Kind === 'series', video = isVideo(x.Kind);
        const book = x.Kind === 'book', f = { res: '', fmt: null, sort: 'best', loose: false, season: series ? 1 : null, episode: null };
        let job = null, state = null, run = 0; const added = {};
        const list = h('div'), bar = h('i'), status = h('span', { class: 'dsc-sub', role: 'status' });
        const chips = ['', '2160p', '1080p', '720p'].map(r => h('button', { type: 'button', class: 'dsc-chip', 'aria-pressed': String(!r), onclick: e => { f.res = r; chips.forEach(c => c.setAttribute('aria-pressed', String(c === e.currentTarget))); draw(); } }, r === '2160p' ? '4K' : r || 'Any quality'));
        const formats = [['Any format', null], ['EPUB', /^EPUB$/], ['PDF', /^PDF$/], ['Comic', /^Comic$/], ['Kindle', /^(MOBI|AZW3)$/]].map(([n, rx]) => h('button', { type: 'button', class: 'dsc-chip', 'aria-pressed': String(!rx), onclick: e => { f.fmt = rx; formats.forEach(c => c.setAttribute('aria-pressed', String(c === e.currentTarget))); draw(); } }, n));
        const loose = h('button', { type: 'button', class: 'dsc-chip', 'aria-pressed': 'false', onclick: e => { f.loose = !f.loose; e.currentTarget.setAttribute('aria-pressed', String(f.loose)); draw(); } }, 'Show poor matches');
        const sort = h('select', { 'aria-label': 'Sort releases', onchange: e => { f.sort = e.target.value; draw(); } }, h('option', { value: 'best' }, 'Best first'), h('option', { value: 'seed' }, 'Most seeders'), h('option', { value: 'big' }, 'Largest'), h('option', { value: 'small' }, 'Smallest'));
        const range = (n, all, one) => [h('option', { value: '' }, all), ...Array.from({ length: n }, (_, i) => h('option', { value: i + 1 }, one + ' ' + (i + 1)))];
        const season = series && h('select', { 'aria-label': 'Season', onchange: e => { f.season = +e.target.value || null; if (!f.season) { f.episode = null; ep.value = ''; } ep.disabled = !f.season; start(); } }, range(30, 'All seasons', 'Season'));
        const ep = series && h('select', { 'aria-label': 'Episode', onchange: e => { f.episode = +e.target.value || null; start(); } }, range(40, 'Whole season', 'Episode'));
        if (season) season.value = '1';
        box.append(h('div', { class: 'dsc-bar' }, h('h2', null, 'Releases'), season, ep, h('span', { class: 'sp' }), status), h('div', { class: 'dsc-prog' }, bar), h('div', { class: 'dsc-bar', style: 'margin-top:1em' }, video && chips, book && formats, loose, h('span', { class: 'sp' }), sort), list);

        async function start() {
            const mine = ++run; clearTimeout(timer); state = null; bar.style.width = '4%'; status.textContent = 'Asking Jackett…'; list.replaceChildren();
            try {
                job = (await call('POST', 'Search', { Kind: x.Kind, Title: x.Name, Artist: x.Artist, Year: video ? x.Year : null, Season: f.season, Episode: f.episode })).Id;
                poll(mine);
            } catch (e) { if (t === turn && mine === run) { status.textContent = ''; bar.style.width = '0'; list.replaceChildren(bad(e.message)); } }
        }
        async function poll(mine) {
            if (t !== turn || mine !== run) return;
            try { const s = await call('GET', 'Search/' + job); if (t !== turn || mine !== run) return; state = s; draw(); if (s.Done) return; } catch (_) { /* try again */ }
            timer = setTimeout(() => poll(mine), 1500);
        }
        function draw() {
            if (!state) return;
            bar.style.width = Math.max(4, 100 * state.Finished / state.Total) + '%';
            status.textContent = state.Done ? `${state.Total - state.Failed.length} of ${state.Total} indexers answered` : `Checked ${state.Finished} of ${state.Total} indexers…`;
            const by = { best: (a, b) => b.Score - a.Score, seed: (a, b) => b.Seeders - a.Seeders, big: (a, b) => b.Size - a.Size, small: (a, b) => a.Size - b.Size }[f.sort];
            const hit = state.Results.filter(r => (f.loose || r.IsMatch) && (!f.res || r.Resolution === f.res) && (!f.fmt || r.Tags.some(g => f.fmt.test(g)))).sort(by);
            const hidden = state.Results.filter(r => !r.IsMatch).length;
            loose.textContent = `Show poor matches${hidden ? ` (${hidden})` : ''}`;
            if (!hit.length) return list.replaceChildren(state.Done ? empty('search_off', 'No matching releases.', h('br'), series ? 'Try another season, or search for the whole season.' : video ? 'Try any quality, or show poor matches.' : 'Try show poor matches, or search with fewer words.') : h('div', { class: 'dsc-empty' }, 'Looking for releases…'));
            const top = f.sort === 'best' && hit[0].IsMatch && !hit[0].IsCam && hit[0].Seeders > 0 ? hit[0] : null;
            list.replaceChildren(...hit.slice(0, 120).map(r => row(r, r === top)));
        }
        function row(r, best) {
            const b = h('button', { type: 'button', class: 'dsc-btn', disabled: !!added[r.Id] }, icon(added[r.Id] ? 'check' : 'download'), h('span', null, added[r.Id] || 'Download'));
            const s = video && h('button', { type: 'button', class: 'dsc-btn' + (best ? ' go' : ''), disabled: !!added[r.Id] || !r.Seeders, title: r.Seeders ? 'Watch while it downloads' : 'Nobody is sharing this release right now', 'aria-label': 'Stream: ' + r.Title }, icon('play_arrow'), h('span', null, 'Stream'));
            b.setAttribute('aria-label', (added[r.Id] || 'Download') + ': ' + r.Title);
            const err = h('div', { class: 'cam', role: 'alert', hidden: true });
            const add = async stream => {
                added[r.Id] = 'Adding…'; b.disabled = true; if (s) s.disabled = true; b.lastChild.textContent = 'Adding…'; err.hidden = true;
                try {
                    const a = await call('POST', 'Add', { JobId: job, ReleaseId: r.Id, Kind: x.Kind, Title: x.Name, Artist: x.Artist, TmdbId: x.TmdbId || '', Year: x.Year, Season: f.season, Episode: f.episode, Stream: stream, Poster: x.Poster });
                    added[r.Id] = 'Added'; badge();
                    if (stream && t === turn) return watch({ Tag: a.Tag, Title: x.Name, Year: x.Year, Poster: x.Poster, Kind: x.Kind }, () => detail(x));
                } catch (e) { delete added[r.Id]; b.disabled = false; if (s) s.disabled = !r.Seeders; err.textContent = e.message; err.hidden = false; }
                b.replaceChildren(icon(added[r.Id] ? 'check' : 'download'), h('span', null, added[r.Id] || 'Download'));
            };
            b.addEventListener('click', () => add(false));
            if (s) s.addEventListener('click', () => add(true));
            if (!video) b.classList.toggle('go', best);
            return h('div', { class: 'dsc-row' + (best ? ' best' : '') },
                h('div', { class: 'res' }, video ? (r.Resolution === '2160p' ? '4K' : r.Resolution || '–') : (r.Tags.find(g => /^(FLAC|ALAC|MP3|AAC|Opus|EPUB|PDF|MOBI|AZW3|Comic|FB2|DjVu|Ebook)$/.test(g)) || '–')),
                h('div', { class: 't' }, best && h('span', { class: 'dsc-best' }, 'Best pick'), r.Title, h('div', { class: 'dsc-sub' }, r.IsCam && h('span', { class: 'cam' }, 'Cinema recording · '), [r.Tags.join(' · '), r.Trackers.slice(0, 3).join(', ') + (r.Trackers.length > 3 ? ` +${r.Trackers.length - 3}` : ''), age(r.Published)].filter(Boolean).join(' · ')), err),
                h('div', { class: 'num s' }, size(r.Size)),
                h('div', { class: 'num p' + (r.Seeders < 5 ? ' lo' : ''), title: 'Seeders' }, r.Seeders + (r.Seeders === 1 ? ' seeder' : ' seeders')), h('div', { class: 'acts' }, s, b));
        }
        start();
    }

    // Waits until enough has arrived, then hands over to Jellyfin's own player.
    function watch(d, goBack) {
        stop(); const t = turn; top();
        let file = null, begun = false, tries = 0;
        const bar = h('i'), text = h('p', { class: 'dsc-over', role: 'status' }, 'Adding to qBittorrent…'), sub = h('p', { class: 'dsc-sub' }), note = h('div'), pick = h('div', { class: 'dsc-bar' }), act = h('div', { class: 'dsc-bar' });
        const info = h('div', { class: 'dsc-watch' }, h('h1', null, d.Title), text, pick, h('div', { class: 'dsc-prog' }, bar), sub, note, act);
        show(h('button', { class: 'dsc-btn bare', type: 'button', onclick: goBack }, icon('arrow_back'), 'Back'), h('div', { class: 'dsc-hero' }, poster(d.Poster, d.Title), info),
            h('p', { class: 'dsc-sub' }, 'You can leave this page. The download carries on, and is added to your library when it finishes.'));
        const choose = s => {
            if (s.Files.length < 2) return pick.replaceChildren();
            if (pick.firstChild) { if (document.activeElement !== pick.firstChild) pick.firstChild.value = s.File; return; }
            const sel = h('select', { 'aria-label': 'What to watch', onchange: e => { file = +e.target.value; begun = false; clearTimeout(timer); act.replaceChildren(); note.replaceChildren(); text.textContent = 'Switching…'; bar.style.width = '0'; poll(); } }, s.Files.map(f => h('option', { value: f.Index }, f.Name)));
            sel.value = s.File; pick.append(sel);
        };
        async function poll() {
            if (t !== turn) return;
            const asked = file;
            try {
                const s = await call('POST', 'Watch/' + d.Tag, { File: file });
                if (t !== turn || asked !== file) return;
                tries = 0; if (s.State !== 'choose') choose(s);
                if (s.State === 'choose') {
                    text.textContent = 'What would you like to watch?'; sub.textContent = '';
                    pick.replaceChildren(...s.Files.map(f => h('button', { type: 'button', class: 'dsc-chip', onclick: () => { file = f.Index; pick.replaceChildren(); text.textContent = 'Starting…'; poll(); } }, f.Name)));
                    return pick.firstChild.focus();
                }
                bar.style.width = 100 * s.Percent + '%';
                sub.textContent = [s.Speed ? size(s.Speed) + '/s' : s.State === 'ready' ? null : 'Waiting for seeders', s.Seeds ? s.Seeds + (s.Seeds === 1 ? ' seeder' : ' seeders') : null].filter(Boolean).join(' · ');
                text.textContent = { details: 'Getting the file list…', buffering: `Loading the start of the video… ${Math.floor(100 * s.Percent)}%`, checking: 'Almost ready…', ready: 'Ready to play.' }[s.State];
                if (s.State === 'ready') {
                    act.replaceChildren(h('button', { type: 'button', class: 'dsc-btn go', onclick: () => play(s.ItemId) }, icon('play_arrow'), 'Play'));
                    if (s.Slow) note.replaceChildren(h('div', { class: 'dsc-note' }, 'This is downloading slower than it plays, so it may pause to catch up. Waiting a few minutes helps.'));
                    else if (!begun) play(s.ItemId);
                    begun = true; return;
                }
            } catch (e) {
                if (t !== turn || asked !== file) return;
                if (++tries > 2) { text.textContent = 'This can\'t be streamed right now.'; act.replaceChildren(h('button', { type: 'button', class: 'dsc-btn', onclick: () => { tries = 0; act.replaceChildren(); note.replaceChildren(); poll(); } }, icon('refresh'), 'Try again')); return note.replaceChildren(bad(e.message)); }
            }
            timer = setTimeout(poll, 2000);
        }
        poll();
    }

    // Asks Jellyfin to play in this browser. That goes over its live connection, which isn't always up, so check that it worked.
    async function play(id) {
        const t = turn, wait = ms => new Promise(r => setTimeout(r, ms));
        const until = async (ok, ms) => { for (const end = Date.now() + ms; Date.now() < end; await wait(200)) if (ok()) return true; return ok(); };
        const gone = () => t !== turn || !!document.querySelector('video');
        try {
            const mine = (await ApiClient.getSessions({ deviceId: ApiClient.deviceId() })).find(s => s.UserId === ApiClient.getCurrentUserId());
            await ApiClient.sendPlayCommand(mine.Id, { ItemIds: id, PlayCommand: 'PlayNow' });
            if (await until(gone, 5000)) return;
        } catch (_) { /* use the video's own page instead */ }
        if (!gone()) window.location.hash = '#/details?id=' + id;
    }

    const label = d => {
        if (d.Status === 'imported' && d.Compress === 'running') return ['', `In your library · compressing on the GPU ${Math.floor(100 * (d.CompressPercent || 0))}%`];
        if (d.Status === 'imported' && d.Compress === 'waiting') return ['', 'In your library · waiting to compress'];
        if (d.Status === 'imported' && d.Compress === 'failed') return ['warn', 'In your library · ' + (d.Message || 'compression failed, the original was kept')];
        if (d.Status === 'imported' && d.Compress === 'done') return ['done', 'In your library' + (d.SavedBytes > 0 ? ` · compressed, saved ${size(d.SavedBytes)}` : ' · already compact, kept as it was')];
        if (d.Status === 'imported') return ['done', 'In your library'];
        if (d.Status === 'attention') return ['warn', d.Message];
        if (d.State === null || d.State === undefined) return ['warn', 'No longer in qBittorrent'];
        if (/^(paused|stopped)DL/.test(d.State)) return ['', 'Paused'];
        if (d.Builtin && d.Progress >= 1) return ['', 'Finished streaming, handing over to qBittorrent…'];
        if (/error|missing/i.test(d.State)) return ['warn', 'qBittorrent reports a problem with this download'];
        if (/metaDL/i.test(d.State)) return ['', 'Getting details…'];
        if (d.Progress >= 1) return ['', 'Finished, adding to your library…'];
        return ['', [d.Builtin && 'Streaming', Math.floor(d.Progress * 100) + '%', d.Speed ? size(d.Speed) + '/s' : 'Waiting for seeders', d.Speed && eta(d.Eta)].filter(Boolean).join(' · ')];
    };

    function downloads() {
        stop(); backdrop(null); const t = turn; const box = h('div');
        show(h('div', { class: 'dsc-bar' }, h('h2', null, 'Downloads')), box);
        const act = async (d, a) => { if (a === 'remove' && !confirm(`Remove "${d.Title}" from this list and from qBittorrent? The downloaded files stay on the drive.`)) return; try { await call('POST', `Downloads/${d.Tag}/${a}`); clearTimeout(timer); load(); } catch (e) { box.prepend(bad(e.message)); } };
        const button = (d, a, ic, text) => h('button', { type: 'button', class: 'dsc-btn bare', title: text, 'aria-label': `${text}: ${d.Title}`, 'data-k': d.Tag + a, onclick: () => act(d, a) }, icon(ic));
        async function load() {
            if (t !== turn) return;
            try {
                const l = await call('GET', 'Downloads'); if (t !== turn) return;
                const focus = document.activeElement && document.activeElement.dataset ? document.activeElement.dataset.k : null;
                box.replaceChildren(...(l.length ? l.map(d => {
                    const [c, text] = label(d), paused = /^(paused|stopped)/.test(d.State || ''), going = d.Status === 'downloading' && d.State && d.Progress < 1;
                    const p = h('i'); p.style.width = 100 * (d.Progress || 0) + '%';
                    return h('div', { class: 'dsc-dl' }, poster(d.Poster, '', d.Kind), h('div', null, h('strong', null, (d.Artist ? d.Artist + ' – ' : '') + d.Title + (d.Year ? ` (${d.Year})` : '') + (d.Season ? ` · Season ${d.Season}` : '')), h('div', { class: 'dsc-sub', style: 'overflow-wrap:anywhere' }, d.Release), going && h('div', { class: 'dsc-prog' }, p), h('div', { class: c }, text, d.Size ? h('span', { class: 'dsc-sub' }, ' · ' + size(d.Size)) : null)),
                        h('div', { class: 'acts' }, d.State && isVideo(d.Kind || 'movie') && h('button', { type: 'button', class: 'dsc-btn', 'aria-label': 'Watch: ' + d.Title, 'data-k': d.Tag + 'watch', onclick: () => watch(d, downloads) }, icon('play_arrow'), h('span', null, 'Watch')), d.Status === 'attention' && button(d, 'retry', 'refresh', 'Try adding to library again'), going && button(d, paused ? 'resume' : 'pause', paused ? 'play_arrow' : 'pause', paused ? 'Resume' : 'Pause'), button(d, 'remove', 'close', 'Remove')));
                }) : [empty('download', 'Nothing here yet.', h('br'), 'Downloads you start from Discover show up here.')]));
                if (focus) { const n = box.querySelector(`[data-k="${focus}"]`); if (n) n.focus(); }
                count(l);
            } catch (e) { if (t === turn) box.replaceChildren(bad(e.message)); return; }
            timer = setTimeout(load, 3000);
        }
        load();
    }

    const count = l => { const n = l.filter(d => d.Status === 'downloading' && d.State).length; $('dscCount').hidden = !n; $('dscCount').textContent = n; };
    const badge = async () => { try { count(await call('GET', 'Downloads')); } catch (_) { /* shown on the Downloads view */ } };

    $('dscForm').addEventListener('submit', e => { e.preventDefault(); search(); });
    page.querySelectorAll('[data-kind]').forEach(b => b.addEventListener('click', () => { setKind(b.dataset.kind); if ($('dscQuery').value.trim()) search(); }));
    $('dscDownloads').addEventListener('click', downloads);
    // Other plugins can show this page themselves and open a title in it. The For You plugin does, on the home page.
    page.addEventListener('discover-open', e => {
        e.preventDefault();
        const x = e.detail;
        if (isVideo(x.Kind)) setKind(x.Kind);
        detail({ ...x, Back: () => page.dispatchEvent(new CustomEvent('discover-close')) });
        const b = view.querySelector('button'); if (b) b.focus({ preventScroll: true });
    });
    page.addEventListener('viewshow', () => { if (!view.childNodes.length) home(); badge(); clearInterval(dlTimer); dlTimer = setInterval(badge, 20000); $('dscQuery').focus(); });
    page.addEventListener('viewhide', () => { clearInterval(dlTimer); stop(); view.replaceChildren(); });
}
