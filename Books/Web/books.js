// Adds shelves and recommendations to the Books page, and opens books in this plugin's own reader.
(() => {
    if (window.booksPlugin) return;
    window.booksPlugin = true;
    const version = (document.currentScript && document.currentScript.src.split('?')[1]) || '';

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
    const api = () => window.ApiClient;
    const user = () => { try { return api() && api().getCurrentUserId(); } catch (_) { return null; } };
    const url = (p, q) => api().getUrl('BooksPlugin/' + p, q);
    const size = b => !b ? '–' : b >= 1e9 ? (b / 1e9).toFixed(1) + ' GB' : b >= 1e6 ? Math.round(b / 1e6) + ' MB' : 'under 1 MB';

    const css = `
.bk{--a:var(--jf-palette-primary-main,#00a4dc);color:#f4f4f4;padding:.6em 3.3% 0;position:relative}
.bk *,.bk-over *{box-sizing:border-box}
.bk button,.bk-over button{font:inherit;color:inherit;cursor:pointer;background:none;border:0}
.bk :focus-visible,.bk-over :focus-visible{outline:2px solid var(--a);outline-offset:3px}
.bk-find{display:flex;gap:.5em;max-width:34em;margin:.4em 0 1.6em}
.bk-find input{flex:1;min-width:0;font:inherit;color:inherit;background:rgba(255,255,255,.09);border:1px solid rgba(255,255,255,.14);border-radius:.4em;padding:.7em .9em}
.bk-find button{background:rgba(255,255,255,.14);border-radius:.4em;padding:0 1.1em}
.bk-row{margin:0 0 1.7em}
.bk-head{display:flex;align-items:center;gap:.3em;margin-bottom:.55em}
.bk-head h2{flex:1;margin:0;font-size:1.25em;font-weight:600}
.bk-head button{width:2.3em;height:2.3em;border-radius:50%;display:flex;align-items:center;justify-content:center}.bk-head button:hover{background:rgba(255,255,255,.13)}
.bk-list{list-style:none;margin:0;padding:.3em .2em .5em;display:flex;gap:1em;overflow-x:auto;scrollbar-width:none;scroll-snap-type:x proximity}
.bk-list::-webkit-scrollbar{display:none}
.bk-list li{position:relative;flex:none;width:clamp(8.2em,11.5vw,10.6em);scroll-snap-align:start}
.bk-card{display:block;width:100%;padding:0!important;text-align:left}
.bk-art{display:block;position:relative;aspect-ratio:2/3;border-radius:.35em;overflow:hidden;background:#26262b;box-shadow:0 2px 10px rgba(0,0,0,.35);transition:transform .16s}
.bk-card:hover .bk-art,.bk-card:focus-visible .bk-art{transform:scale(1.035)}
.bk-art img{width:100%;height:100%;object-fit:cover;display:block}
.bk-art .none{position:absolute;inset:0;padding:.8em;display:flex;align-items:center;justify-content:center;text-align:center;font-weight:600;overflow:hidden;overflow-wrap:anywhere}
.bk-art .go{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;background:rgba(0,0,0,.45);opacity:0;transition:opacity .16s}
.bk-card:hover .go,.bk-card:focus-visible .go{opacity:1}.bk-art .go .material-icons{font-size:2.6em}
.bk-bar{position:absolute;left:0;right:0;bottom:0;height:4px;background:rgba(0,0,0,.6)}.bk-bar i{display:block;height:100%;background:var(--a)}
.bk-tag{position:absolute;left:.4em;top:.4em;background:var(--a);color:#fff;border-radius:.3em;padding:.15em .5em;font-size:.78em}
.bk-name{display:block;margin-top:.5em;font-weight:500;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;color:inherit;text-decoration:none}a.bk-name:hover{text-decoration:underline}
.bk-sub{display:block;font-size:.86em;color:rgba(255,255,255,.72);white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.bk-no{position:absolute;right:.35em;top:.35em;width:2em;height:2em;border-radius:50%;background:rgba(0,0,0,.72)!important;display:flex;align-items:center;justify-content:center;opacity:0}
.bk-no .material-icons{font-size:1.15em}.bk-list li:hover .bk-no,.bk-no:focus-visible{opacity:1}
@media(max-width:600px){.bk{padding-right:2.3em}}
@media(hover:none){.bk-no{opacity:.85}.bk-art .go{display:none}}
.bk-gone{aspect-ratio:2/3;border-radius:.35em;border:1px dashed rgba(255,255,255,.3);display:flex;flex-direction:column;gap:.6em;align-items:center;justify-content:center}.bk-gone button{text-decoration:underline}
.bk-note{color:rgba(255,255,255,.72);font-size:.92em;margin:0 0 1.4em}
.bk-wait{height:17em;border-radius:.5em;background:linear-gradient(90deg,rgba(255,255,255,.035),rgba(255,255,255,.08),rgba(255,255,255,.035)) 0 0/200% 100%;animation:bkw 1.6s linear infinite;margin-bottom:1.7em}@keyframes bkw{to{background-position:-200% 0}}
.bk-over{position:fixed;inset:0;z-index:1250;background:rgba(0,0,0,.72);display:flex;align-items:center;justify-content:center;padding:2vh 1em;color:#f4f4f4;--a:var(--jf-palette-primary-main,#00a4dc)}
.bk-box{width:min(58em,100%);max-height:94vh;background:#1b1b1f;border-radius:.8em;display:flex;flex-direction:column;overflow:hidden;box-shadow:0 12px 60px rgba(0,0,0,.6);position:relative}
.bk-in{overflow:auto;padding:1.6em 1.8em;overscroll-behavior:contain}
.bk-top{display:flex;gap:1.5em}.bk-top .bk-art{width:9.5em;flex:none;align-self:flex-start}
.bk-top h2{margin:0 2em .2em 0;font-size:1.6em;line-height:1.2;overflow-wrap:anywhere}.bk-top p{margin:.7em 0 0;line-height:1.55;color:rgba(255,255,255,.85);max-height:11em;overflow:auto;white-space:pre-line}
.bk-x{position:absolute;right:.7em;top:.7em;width:2.6em;height:2.6em;border-radius:50%;z-index:1;display:flex;align-items:center;justify-content:center;background:#2c2c32!important}
.bk-chips{display:flex;flex-wrap:wrap;gap:.45em;align-items:center;margin:1.4em 0 .7em}
.bk-chips button{padding:.45em .95em;border-radius:2em;background:rgba(255,255,255,.1)}.bk-chips button[aria-pressed=true]{background:#fff;color:#111}
.bk-chips .st{margin-left:auto;font-size:.88em;color:rgba(255,255,255,.72)}
.bk-prog{height:3px;background:rgba(255,255,255,.1);border-radius:2px;overflow:hidden}.bk-prog i{display:block;height:100%;width:0;background:var(--a);transition:width .3s}
.bk-rel{display:grid;grid-template-columns:5.4em 1fr auto;gap:.2em 1em;align-items:center;padding:.8em .2em;border-bottom:1px solid rgba(255,255,255,.09)}
.bk-rel .f{font-weight:600;font-size:.92em}.bk-rel .t{min-width:0;overflow-wrap:anywhere}.bk-rel small{display:block;color:rgba(255,255,255,.72);margin-top:.2em}
.bk-rel small.w{color:#ffc46b}.bk-rel .b{display:inline-block;background:var(--a);color:#fff;border-radius:.3em;padding:.05em .5em;font-size:.8em;margin-right:.5em}
.bk-dl{background:rgba(255,255,255,.13)!important;border-radius:.4em;padding:.6em 1em!important;white-space:nowrap}.bk-dl.go{background:var(--a)!important;color:#fff!important}.bk-dl:disabled{opacity:.65;cursor:default}
.bk-empty{padding:2em 1em;text-align:center;color:rgba(255,255,255,.75);line-height:1.6}
.bk-err{color:#ff9c9c;margin:.4em 0 0;grid-column:1/-1}
@media(max-width:600px){.bk-in{padding:1.2em 1em}.bk-top .bk-art{width:6.5em}.bk-rel{grid-template-columns:1fr auto}.bk-rel .f{grid-column:1/-1}}
@media(prefers-reduced-motion:reduce){.bk *{transition:none!important;animation:none!important}}`;

    // ---- The reader ----
    const reader = () => import(url('reader.js') + '?' + version);
    async function read(id, again) {
        try { (await reader()).read(id, again); }
        catch (_) { alert('The book reader couldn’t be loaded. Check the connection to Jellyfin.'); }
    }
    window.addEventListener('books-closed', e => {
        // The place has just changed. Update that shelf and leave the rest alone.
        setTimeout(async () => {
            try { const d = await api().getJSON(url('Shelves')); if (!kept) return; kept.Reading = d.Reading; const b = document.querySelector('.bk'); if (b && b.dataset.full) fill(b, kept); } catch (_) { /* next visit */ }
        }, 500);
        if (e.detail.next) read(e.detail.next);
    });

    // Play buttons start Jellyfin's reader. For books, start this one instead.
    const types = new Map();
    const typeOf = async id => { if (!types.has(id)) types.set(id, (await api().getItem(user(), id)).Type); return types.get(id); };
    const shown = () => { const m = /^#\/details\?.*?\bid=([0-9a-f]{32})/i.exec(location.hash); return m && m[1]; };
    let passing = null;
    document.addEventListener('click', e => {
        if (!e.target.closest || e.target === passing) return;
        const b = e.target.closest('[data-action="play"],[data-action="resume"],#itemDetailPage .btnPlay,#itemDetailPage .btnReplay');
        if (!b || b.closest('.bk')) return;
        const card = b.closest('[data-id]'), id = card ? card.dataset.id : shown(), kind = card && card.dataset.type ? card.dataset.type : types.get(id);
        if (!id || (kind && kind !== 'Book')) return;
        const again = b.classList.contains('btnReplay');
        e.preventDefault(); e.stopImmediatePropagation();
        if (kind === 'Book') return read(id, again);
        // Not sure yet what this is: find out, and press the button again if it isn't a book.
        const t = e.target;
        typeOf(id).catch(() => null).then(k => { if (k === 'Book') return read(id, again); passing = t; try { t.click(); } finally { passing = null; } });
    }, true);

    function label() {
        const id = shown(); if (!id || !user()) return;
        typeOf(id).then(k => { if (k === 'Book') document.querySelectorAll('#itemDetailPage:not(.hide) .btnPlay').forEach(b => { if (b.title !== 'Read') { b.title = 'Read'; b.setAttribute('aria-label', 'Read'); } }); }).catch(() => {});
    }

    // ---- Finding a book to download ----
    const call = async (type, path, body) => {
        try { return await api().ajax({ type, url: api().getUrl('DiscoverPlugin/' + path), data: body ? JSON.stringify(body) : undefined, contentType: 'application/json', dataType: 'json' }); }
        catch (e) { let m = e && e.status === 404 ? 'This needs the Discover plugin. Install or update it, then try again.' : 'Something went wrong. Try again.'; try { m = (await e.json()).Message || m; } catch (_) { /* no details sent */ } throw new Error(m); }
    };
    const FORMATS = { all: ['Any format', () => true], epub: ['EPUB', r => r.Tags.includes('EPUB')], pdf: ['PDF', r => r.Tags.includes('PDF')], comic: ['Comic', r => r.Tags.includes('Comic')], kindle: ['Kindle', r => r.Tags.some(t => t === 'MOBI' || t === 'AZW3')] };
    const added = new Map();

    function get(x) {
        const from = document.activeElement, seen = new Set(); let gone = false, timer = 0, job = null, state = null, format = 'all', whole = false;
        const close = back => { if (gone) return; gone = true; clearTimeout(timer); over.remove(); document.removeEventListener('keydown', keys, true); window.removeEventListener('popstate', pop); if (back !== true && history.state && history.state.booksGet) history.back(); if (from && from.isConnected) from.focus({ preventScroll: true }); marks(); };
        const pop = e => { if (!(e.state && e.state.booksGet)) close(true); };
        const keys = e => {
            if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); return close(); }
            if (e.key !== 'Tab') return;
            const all = [...over.querySelectorAll('button:not(:disabled),a[href]')], a = all[0], z = all[all.length - 1];
            if (!over.contains(document.activeElement) || (e.shiftKey ? document.activeElement === a : document.activeElement === z)) { e.preventDefault(); (e.shiftKey ? z : a).focus(); }
        };
        const bar = h('i'), status = h('span', { class: 'st', role: 'status' }), list = h('div'), about = h('p'), shut = h('button', { type: 'button', class: 'bk-x', title: 'Close', 'aria-label': 'Close', onclick: close }, icon('close'));
        const chips = Object.entries(FORMATS).map(([k, f]) => h('button', { type: 'button', 'aria-pressed': String(k === format), onclick: e => { format = k; chips.forEach(c => c.setAttribute('aria-pressed', String(c === e.currentTarget))); draw(); } }, f[0]));
        const sets = h('button', { type: 'button', 'aria-pressed': 'false', hidden: true, onclick: e => { whole = !whole; e.currentTarget.setAttribute('aria-pressed', String(whole)); draw(); } }, 'Whole series');
        const over = h('div', { class: 'bk-over', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Get ' + x.Name, onclick: e => { if (e.target === over) close(); } }, h('div', { class: 'bk-box' }, shut, h('div', { class: 'bk-in' },
            h('div', { class: 'bk-top' }, x.Cover && h('span', { class: 'bk-art' }, h('img', { src: x.Cover, alt: '' })), h('div', null, h('h2', null, x.Name), h('div', { class: 'bk-sub' }, [x.Author, x.Year, x.Rating > 0 && '★ ' + x.Rating.toFixed(1)].filter(Boolean).join(' · ')), about)),
            h('div', { class: 'bk-chips' }, chips, sets, status), h('div', { class: 'bk-prog' }, bar), list)));
        document.body.append(over); document.addEventListener('keydown', keys, true); window.addEventListener('popstate', pop); history.pushState({ ...history.state, booksGet: true }, ''); shut.focus();
        about.textContent = x.Overview || '';
        if (!x.Overview && /^ol:/.test(x.Id || '')) api().getJSON(url('Overview', { id: x.Id })).then(r => { about.textContent = r.Text || ''; }).catch(() => {});

        // A subtitle is rarely part of a release's name.
        const title = x.Name.replace(/\([^)]*\)/g, ' ').split(/[:;]/)[0].trim() || x.Name;
        async function start() {
            bar.style.width = '4%'; status.textContent = 'Asking your indexers…'; list.replaceChildren();
            try { job = (await call('POST', 'Search', { Kind: 'book', Title: title, Artist: x.Comic ? null : x.Author })).Id; poll(); }
            catch (e) { status.textContent = ''; bar.style.width = '0'; list.replaceChildren(h('p', { class: 'bk-err', role: 'alert' }, e.message)); }
        }
        async function poll() {
            if (gone) return;
            try { const s = await call('GET', 'Search/' + job); if (gone) return; state = s; draw(); if (s.Done) return; } catch (_) { /* try again */ }
            timer = setTimeout(poll, 1500);
        }
        function draw() {
            if (!state) return;
            bar.style.width = Math.max(4, 100 * state.Finished / state.Total) + '%';
            const good = state.Results.filter(r => r.IsMatch && r.Seeders > 0).sort((a, b) => b.Score - a.Score), hit = good.filter(r => FORMATS[format][1](r) && (!whole || r.Tags.includes('Collection')));
            sets.hidden = !good.some(r => r.Tags.includes('Collection'));
            status.textContent = state.Done ? `${hit.length} release${hit.length === 1 ? '' : 's'}` : `Checked ${state.Finished} of ${state.Total} indexers…`;
            if (!hit.length) return list.replaceChildren(h('div', { class: 'bk-empty' }, state.Done ? [good.length ? 'Nothing in this format.' : 'No book files are being shared for this title right now.', h('br'), good.length ? 'Try another format.' : 'Audiobooks and other files are left out. Try again later.'] : 'Looking for books…'));
            const focus = list.contains(document.activeElement) && document.activeElement.dataset.r;
            list.replaceChildren(...hit.slice(0, 60).map((r, i) => row(r, i === 0 && !whole && format === 'all')));
            if (focus) { const b = list.querySelector(`[data-r="${focus}"]`); if (b) b.focus({ preventScroll: true }); }
        }
        function row(r, best) {
            const names = r.Tags.filter(t => /^(EPUB|PDF|MOBI|AZW3|Comic|FB2|DjVu|Ebook)$/.test(t)), open = names.some(t => /^(EPUB|PDF|Comic|Ebook)$/.test(t)), done = added.get(r.Id);
            const b = h('button', { type: 'button', class: 'bk-dl' + (best ? ' go' : ''), 'data-r': r.Id, disabled: !!done, 'aria-label': (done || 'Download') + ': ' + r.Title }, done || 'Download'), err = h('p', { class: 'bk-err', role: 'alert', hidden: true });
            b.addEventListener('click', async () => {
                added.set(r.Id, 'Adding…'); b.disabled = true; b.textContent = 'Adding…'; err.hidden = true;
                try { await call('POST', 'Add', { JobId: job, ReleaseId: r.Id, Kind: 'book', Title: x.Name, Artist: x.Author, TmdbId: '', Year: x.Year, Stream: false, Poster: x.Cover }); added.set(r.Id, 'Added'); }
                catch (e) { added.delete(r.Id); err.textContent = e.message; err.hidden = false; }
                b.textContent = added.get(r.Id) || 'Download'; b.disabled = added.has(r.Id);
            });
            return h('div', { class: 'bk-rel' }, h('div', { class: 'f' }, names.length ? names.join(', ') : 'Ebook'), h('div', { class: 't' }, best && h('span', { class: 'b' }, 'Best pick'), r.Title,
                h('small', null, [size(r.Size), r.Seeders + (r.Seeders === 1 ? ' seeder' : ' seeders'), r.Tags.includes('Collection') && 'Whole series or set', r.Tags.includes('Other language') && 'May be in another language', r.Trackers[0]].filter(Boolean).join(' · ')),
                !open && h('small', { class: 'w' }, 'For Kindle and other e-readers. It can’t be read here in the browser.')), b, err);
        }
        start();
    }

    // ---- Shelves on the Books page ----
    let kept = null, keptFor = null, at = 0, loading = null;
    async function load() {
        const id = user();
        if (kept && keptFor === id && Date.now() - at < 10 * 60e3) return kept;
        if (!loading) loading = api().getJSON(url('Shelves')).then(d => { kept = d; keptFor = id; at = Date.now(); return d; }).finally(() => { loading = null; });
        return loading;
    }

    const hide = (x, hidden) => api().ajax({ type: 'POST', url: url('Hide'), data: JSON.stringify({ Id: x.Id, Hidden: hidden }), contentType: 'application/json' });

    // Covers from the catalogues can be slow, and a browser only loads a few things at once. Without a limit
    // they would hold up Jellyfin's own pages, so only four load at a time, and only those in view.
    const line = new Set(), busy = new Map();
    const pump = () => {
        for (const [img, stop] of busy) if (!img.isConnected || !img.offsetParent) stop(true);
        for (const img of line) {
            if (busy.size >= 4) return;
            line.delete(img);
            if (!img.isConnected || !img.offsetParent) { if (img.isConnected) eye.observe(img); continue; }
            const done = left => { clearTimeout(slow); img.onload = img.onerror = null; busy.delete(img); if (left) { img.removeAttribute('src'); if (img.isConnected) eye.observe(img); } };
            const slow = setTimeout(() => { done(); img.replaceWith(h('span', { class: 'none' }, img.dataset.name)); pump(); }, 12000);
            img.onload = () => { done(); pump(); };
            img.onerror = () => { done(); img.replaceWith(h('span', { class: 'none' }, img.dataset.name)); pump(); };
            busy.set(img, done);
            img.src = img.dataset.src;
        }
    };
    const eye = new IntersectionObserver(l => { for (const x of l) if (x.isIntersecting) { eye.unobserve(x.target); line.add(x.target); } pump(); }, { rootMargin: '300px' });

    function card(x, shelf, canGet) {
        const mine = x.LibraryId, none = () => h('span', { class: 'none' }, x.Name);
        // Jellyfin's picture first, then the one inside the book.
        const img = !mine ? h('img', { alt: '', 'data-src': x.Cover, 'data-name': x.Name }) : h('img', { alt: '', loading: 'lazy', src: api().getScaledImageUrl(mine, { type: 'Primary', maxWidth: 340, quality: 90 }), onerror: () => { if (!img.dataset.again) { img.dataset.again = 1; img.src = url('Cover/' + mine); } else img.replaceWith(none()); } });
        const pct = x.Percent ? Math.max(1, Math.min(99, Math.round(x.Percent * 100))) : 0;
        const art = h('span', { class: 'bk-art' }, mine || x.Cover ? img : none(), (mine || canGet) && h('span', { class: 'go' }, icon(mine ? 'menu_book' : 'download')), pct > 0 && h('span', { class: 'bk-bar' }, h('i', { style: `width:${pct}%` })), x.Note && h('span', { class: 'bk-tag' }, 'Next up'));
        const sub = pct ? pct + '% read' : x.Note || [x.Author, x.Year, x.Rating > 0 && '★ ' + x.Rating.toFixed(1)].filter(Boolean).join(' · ');
        if (!mine && x.Cover) eye.observe(img);
        if (mine) return h('li', null, h('button', { type: 'button', class: 'bk-card', 'aria-label': (pct ? 'Continue reading ' : 'Read ') + x.Name, onclick: () => read(mine) }, art), h('a', { class: 'bk-name', href: '#/details?id=' + mine + '&serverId=' + api().serverId(), title: x.Name }, x.Name), h('span', { class: 'bk-sub' }, sub));
        const li = h('li', { 'data-bk': x.Name });
        const open = h('button', { type: 'button', class: 'bk-card', 'aria-label': (canGet ? 'Get ' : '') + x.Name, title: x.Name, onclick: () => canGet ? get(x) : window.open(x.Id.startsWith('al:') ? 'https://anilist.co/manga/' + x.Id.slice(3) : 'https://openlibrary.org/works/' + x.Id.slice(3), '_blank', 'noopener,noreferrer') }, art, h('span', { class: 'bk-name' }, x.Name), h('span', { class: 'bk-sub' }, sub));
        const no = h('button', { type: 'button', class: 'bk-no', title: 'Not interested', 'aria-label': 'Not interested in ' + x.Name, onclick: async () => {
            try {
                await hide(x, true);
                const i = shelf.Items.indexOf(x); shelf.Items.splice(i, 1);
                const undo = h('button', { type: 'button', onclick: async () => { try { await hide(x, false); shelf.Items.splice(i, 0, x); li.replaceChildren(open, no); open.focus(); } catch (_) { undo.textContent = 'Try again'; } } }, 'Undo');
                li.replaceChildren(h('div', { class: 'bk-gone' }, 'Hidden', undo)); undo.focus();
            } catch (_) { no.title = 'That did not work. Try again.'; }
        } }, icon('close'));
        li.append(open, no); return li;
    }

    function row(r, canGet) {
        const list = h('ul', { class: 'bk-list' }, r.Items.map(x => card(x, r, canGet))), move = d => list.scrollBy({ left: d * list.clientWidth * .85, behavior: matchMedia('(prefers-reduced-motion:reduce)').matches ? 'auto' : 'smooth' });
        return h('section', { class: 'bk-row', 'aria-label': r.Name }, h('div', { class: 'bk-head' }, h('h2', null, r.Name), h('button', { type: 'button', 'aria-label': 'Scroll back: ' + r.Name, onclick: () => move(-1) }, icon('chevron_left')), h('button', { type: 'button', 'aria-label': 'Scroll forward: ' + r.Name, onclick: () => move(1) }, icon('chevron_right'))), list);
    }

    async function marks() {
        if (!kept || !kept.CanGet || !document.querySelector('.bk')) return;
        try {
            const l = await api().getJSON(api().getUrl('DiscoverPlugin/Downloads'));
            document.querySelectorAll('.bk li[data-bk] .bk-tag').forEach(t => t.remove());
            for (const d of l.filter(d => d.Kind === 'book')) for (const li of document.querySelectorAll('.bk li[data-bk]')) if (li.dataset.bk === d.Title) { const a = li.querySelector('.bk-art'); if (a && !a.querySelector('.bk-tag')) a.append(h('span', { class: 'bk-tag' }, d.Status === 'downloading' ? (d.Progress > 0 ? Math.floor(d.Progress * 100) + '%' : 'Downloading') : d.Status === 'imported' ? 'In your library' : 'Needs attention')); }
        } catch (_) { /* the shelves work without it */ }
    }

    let drawing = false;
    async function draw() {
        const page = document.querySelector('#booksPage');
        // A folder opened from this page has an address of its own; the shelves belong to the library's front page.
        if (!page || !page.offsetParent || !/^#\/books\b/.test(location.hash) || /[?&]parentId=/.test(location.hash) || drawing || !user() || page.querySelector(':scope > .bk')) return;
        drawing = true;
        const box = h('div', { class: 'bk' }, h('div', { class: 'bk-wait', 'aria-hidden': 'true' }));
        page.prepend(box);
        try {
            const d = await load();
            if (!box.isConnected) return;
            fill(box, d);
        } catch (_) { box.remove(); await new Promise(r => setTimeout(r, 15000)); }
        finally { drawing = false; }
    }
    function fill(box, d) {
        const q = h('input', { type: 'search', placeholder: 'Find a book or comic to download', 'aria-label': 'Find a book or comic to download', enterkeyhint: 'search' });
        box.replaceChildren(...[
            d.CanGet && h('form', { class: 'bk-find', role: 'search', onsubmit: e => { e.preventDefault(); const t = q.value.trim(), i = t.indexOf(' - '); if (t) get(i > 0 ? { Name: t.slice(i + 3), Author: t.slice(0, i) } : { Name: t }); } }, q, h('button', { type: 'submit' }, 'Search')),
            d.Reading.length && row({ Name: 'Continue reading', Items: d.Reading }, d.CanGet), ...d.Rows.map(r => row(r, d.CanGet)),
            d.Offline && h('p', { class: 'bk-note', role: 'status' }, 'Some recommendations are missing because the book catalogues are slow or can’t be reached right now.'),
            h('div', { class: 'bk-head' }, h('h2', null, 'Your library'))
        ].filter(Boolean));
        box.dataset.full = '1';
        marks();
    }
    setInterval(() => { if (!document.hidden) marks(); }, 20000);

    document.head.append(h('style', null, css));
    let queued = false;
    const soon = () => { if (queued) return; queued = true; setTimeout(() => { queued = false; draw(); label(); }, 150); };
    new MutationObserver(soon).observe(document.body, { childList: true, subtree: true });
    document.addEventListener('click', e => { if (busy.size && e.target.closest && e.target.closest('a[href]')) for (const stop of [...busy.values()]) stop(true); }, true);
    window.addEventListener('hashchange', () => { soon(); setTimeout(pump, 0); setTimeout(pump, 300); });
    soon();
})();
