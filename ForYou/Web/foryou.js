// Adds recommendation rows to Jellyfin's home page and opens Discover on top of it.
(() => {
    if (window.forYouPlugin) return;
    window.forYouPlugin = true;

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

    const css = `
.fy{--a:var(--jf-palette-primary-main,#00a4dc);color:#f4f4f4}
.fy *,.fy-over *{box-sizing:border-box}
.fy button{font:inherit;color:inherit;cursor:pointer}
.fy :focus-visible,.fy-over>button:focus-visible{outline:2px solid var(--a);outline-offset:3px}
.fy-bar{display:flex;margin:.4em 3.3% 1.4em}
.fy-find{display:flex;align-items:center;gap:.7em;flex:1;max-width:34em;background:rgba(255,255,255,.08);border:1px solid rgba(255,255,255,.12);border-radius:.6em;padding:.8em 1.1em;text-align:left}
.fy-find span:last-child{color:rgba(255,255,255,.75)}
.fy-find:hover{background:rgba(255,255,255,.14)}
.fy-row{margin-bottom:1.6em}
.fy-head{display:flex;align-items:center;gap:.3em;margin:0 3.3% .7em}
.fy-head h2{flex:1;min-width:0;margin:0}
.fy-head button{background:none;border:0;border-radius:50%;padding:.35em;display:flex}
.fy-head button:hover{background:rgba(255,255,255,.12)}
.fy-list{display:flex;gap:1.1em;overflow-x:auto;padding:.3em 3.3% .6em;margin:0;list-style:none;scroll-snap-type:x proximity;scroll-padding:0 3.3%;scrollbar-width:none}
.fy-list::-webkit-scrollbar{display:none}
.fy-list li{position:relative;flex:0 0 clamp(105px,12vw,168px);scroll-snap-align:start;min-width:0}
.fy-card{display:block;width:100%;background:none;border:0;padding:0;text-align:left}
.fy-art{position:relative;display:block;aspect-ratio:2/3;border-radius:.6em;overflow:hidden;background:linear-gradient(160deg,#2a2f36,#17191d)}
.fy-art img{width:100%;height:100%;object-fit:cover;display:block;transition:transform .2s}
.fy-card:hover img{transform:scale(1.04)}
.fy-art .none{position:absolute;inset:0;display:grid;place-items:center;padding:1em;text-align:center}
.fy-tag{position:absolute;left:.5em;bottom:.5em;background:rgba(0,0,0,.8);border-radius:.4em;padding:.25em .55em;font-size:.8em}
.fy-name{display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden;margin-top:.55em;font-weight:600;line-height:1.3;overflow-wrap:anywhere}
.fy-sub{color:rgba(255,255,255,.68);font-size:.92em}
.fy .fy-no{position:absolute;top:.4em;right:.4em;z-index:1;display:flex;background:rgba(0,0,0,.72);border:0;border-radius:50%;padding:.35em;opacity:0;transition:opacity .15s}
.fy-no .material-icons{font-size:1.15em}
.fy li:hover .fy-no,.fy-no:focus-visible{opacity:1}
@media(hover:none){.fy .fy-no{opacity:.85}}
.fy-gone{aspect-ratio:2/3;border:1px dashed rgba(255,255,255,.25);border-radius:.6em;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:.8em;text-align:center;padding:.6em;color:rgba(255,255,255,.75)}
.fy-gone button{background:rgba(255,255,255,.14);border:0;border-radius:.5em;padding:.5em 1em}
.fy-note{margin:0 3.3% 1.4em;color:rgba(255,255,255,.75)}
.fy-over{position:fixed;inset:0;z-index:1200;overflow-y:auto;overscroll-behavior:contain;background:#101012;color:#f4f4f4}
.fy-over .fy-host{position:relative;min-height:100%;padding-top:3.4em}
.fy-over .fy-close{position:fixed;top:.7em;right:1em;z-index:2;display:flex;background:rgba(0,0,0,.6);color:#fff;border:0;border-radius:50%;padding:.55em;cursor:pointer}
.fy-over .fy-msg{padding:22vh 1.5em;text-align:center;line-height:1.6}
body.fy-lock{overflow:hidden}
@media(prefers-reduced-motion:reduce){.fy *{transition:none!important}}`;

    // ---- Discover on top of the current page ----
    let over = null;

    function close(fromHistory) {
        if (!over) return;
        const o = over; over = null;
        clearInterval(o.watch);
        if (o.page) o.page.dispatchEvent(new CustomEvent('viewhide'));
        o.box.remove();
        document.body.classList.remove('fy-lock');
        document.removeEventListener('keydown', o.keys, true);
        // Take back the entry that made the Back button close this.
        if (!fromHistory && history.state && history.state.forYou) history.back();
        if (o.from && o.from.isConnected) o.from.focus({ preventScroll: true });
        marks();
    }

    async function discover(title) {
        if (over) return;
        const host = h('div', { class: 'fy-host' }, h('div', { class: 'fy-msg' }, 'Opening Discover…'));
        const shut = h('button', { class: 'fy-close', type: 'button', 'aria-label': 'Close', title: 'Close', onclick: () => close() }, icon('close'));
        const box = h('div', { class: 'fy-over', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Discover' }, shut, host);
        const keys = e => {
            if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(); return; }
            if (e.key !== 'Tab') { if (box.contains(e.target)) e.stopPropagation(); return; }
            // Keep the Tab key inside while this is open.
            const all = [...box.querySelectorAll('a[href],button:not(:disabled),input,select,[tabindex="0"]')].filter(x => x.offsetParent !== null || x === shut);
            const first = all[0], last = all[all.length - 1];
            if (e.shiftKey ? document.activeElement === first : document.activeElement === last) { e.preventDefault(); (e.shiftKey ? last : first).focus(); }
        };
        const me = over = { box, keys, from: document.activeElement, page: null };
        document.body.append(box); document.body.classList.add('fy-lock');
        document.addEventListener('keydown', keys, true);
        history.pushState({ ...history.state, forYou: true }, '');
        // Playing a video or following a link moves to another page. Jellyfin doesn't announce that, so keep an eye on the address.
        const here = location.hash;
        me.watch = setInterval(() => { if (location.hash !== here) close(true); }, 200);
        shut.focus();
        try {
            const get = name => api().getUrl('web/ConfigurationPage', { name });
            const [html, code] = await Promise.all([
                fetch(get('Discover')).then(r => { if (!r.ok) throw new Error(); return r.text(); }),
                import(get('discover.js'))
            ]);
            if (over !== me) return;
            const page = new DOMParser().parseFromString(html, 'text/html').querySelector('#DiscoverPage');
            page.removeAttribute('data-role'); page.classList.remove('page');
            host.replaceChildren(document.adoptNode(page));
            me.page = page;
            code.default(page);
            page.addEventListener('discover-close', () => close());
            // An older Discover doesn't know this event, so search for the title there instead.
            const opened = title && !page.dispatchEvent(new CustomEvent('discover-open', { detail: title, cancelable: true }));
            if (!opened) {
                page.dispatchEvent(new CustomEvent('viewshow'));
                if (title) {
                    page.querySelector(`[data-kind="${title.Kind}"]`).click();
                    page.querySelector('#dscQuery').value = title.Name;
                    page.querySelector('#dscForm').requestSubmit();
                }
            }
        } catch (_) {
            if (over === me) host.replaceChildren(h('div', { class: 'fy-msg' }, 'Discover could not be opened. Check that the Discover plugin is installed and turned on.'));
        }
    }

    window.addEventListener('popstate', e => { if (over && !(e.state && e.state.forYou)) close(true); });

    // ---- Rows ----
    let data = null, dataFor = null, loadedAt = 0, loading = null;

    async function load() {
        const id = user();
        if (!id) return null;
        if (data && dataFor === id && Date.now() - loadedAt < 10 * 60e3) return data;
        if (!loading) loading = api().getJSON(api().getUrl('ForYou/Rows')).then(d => { data = d; dataFor = id; loadedAt = Date.now(); return d; }).finally(() => { loading = null; });
        return loading;
    }

    const hide = (x, hidden) => api().ajax({ type: 'POST', url: api().getUrl('ForYou/Hide'), data: JSON.stringify({ Kind: x.Kind, TmdbId: x.TmdbId, Hidden: hidden }), contentType: 'application/json' });

    function card(x, r) {
        const pic = x.LibraryId ? api().getScaledImageUrl(x.LibraryId, { type: 'Primary', maxWidth: 340, quality: 90 }) : x.Poster;
        const art = h('span', { class: 'fy-art' }, pic ? h('img', { src: pic, alt: '', loading: 'lazy', onerror: e => e.target.replaceWith(h('span', { class: 'none' }, x.Name)) }) : h('span', { class: 'none' }, x.Name));
        const open = h('button', { type: 'button', class: 'fy-card', onclick: () => { if (x.LibraryId) location.hash = '#/details?id=' + x.LibraryId; else discover(x); } },
            art, h('span', { class: 'fy-name' }, x.Name), h('span', { class: 'fy-sub' }, [x.Year, x.Kind === 'series' ? 'Show' : null, x.Rating ? '★ ' + x.Rating.toFixed(1) : null].filter(Boolean).join(' · ')));
        const li = h('li', { 'data-fy': x.Kind + ':' + x.TmdbId });
        const no = h('button', { type: 'button', class: 'fy-no', title: 'Not interested', 'aria-label': 'Not interested in ' + x.Name, onclick: async () => {
            try {
                await hide(x, true);
                // Keep the loaded list right too, so coming back to this page doesn't bring the title back.
                const at = r.Items.indexOf(x); r.Items.splice(at, 1);
                const undo = h('button', { type: 'button', onclick: async () => { try { await hide(x, false); r.Items.splice(at, 0, x); li.replaceChildren(open, no); open.focus(); } catch (_) { undo.textContent = 'Try again'; } } }, 'Undo');
                li.replaceChildren(h('div', { class: 'fy-gone' }, 'Hidden', undo)); undo.focus();
            } catch (_) { no.title = 'That did not work. Try again.'; }
        } }, icon('close'));
        li.append(open, no);
        return li;
    }

    function row(r) {
        const list = h('ul', { class: 'fy-list' }, r.Items.map(x => card(x, r)));
        const move = d => list.scrollBy({ left: d * list.clientWidth * .85, behavior: matchMedia('(prefers-reduced-motion:reduce)').matches ? 'auto' : 'smooth' });
        return h('section', { class: 'fy-row', 'aria-label': r.Name }, h('div', { class: 'fy-head' }, h('h2', { class: 'sectionTitle' }, r.Name),
            h('button', { type: 'button', 'aria-label': 'Scroll back: ' + r.Name, onclick: () => move(-1) }, icon('chevron_left')), h('button', { type: 'button', 'aria-label': 'Scroll forward: ' + r.Name, onclick: () => move(1) }, icon('chevron_right'))), list);
    }

    // Shows what Discover is already fetching.
    async function marks() {
        if (!data || !data.CanDiscover || !document.querySelector('.fy')) return;
        try {
            const l = await api().getJSON(api().getUrl('DiscoverPlugin/Downloads'));
            document.querySelectorAll('.fy .fy-tag').forEach(t => t.remove());
            for (const d of l.filter(d => d.Status === 'downloading')) document.querySelectorAll(`.fy [data-fy="${d.Kind}:${d.TmdbId}"] .fy-art`).forEach(a => a.append(h('span', { class: 'fy-tag' }, 'Downloading')));
        } catch (_) { /* the rows work without it */ }
    }

    let drawing = false;
    async function draw() {
        const tab = document.querySelector('#homeTab'), native = tab && tab.querySelector(':scope > .sections');
        if (!native || drawing || !user()) return;
        const fresh = data && dataFor === user() && Date.now() - loadedAt < 10 * 60e3;
        if (tab.querySelector(':scope > .fy') && fresh) return;
        drawing = true;
        try {
            const d = await load();
            if (!d || !native.isConnected) return;
            tab.querySelectorAll(':scope > .fy').forEach(x => x.remove());
            // The best row goes first, the rest after Jellyfin's own rows.
            const first = d.Rows.slice(0, 1), rest = d.Rows.slice(1);
            native.before(h('div', { class: 'fy' },
                d.CanDiscover && h('div', { class: 'fy-bar' }, h('button', { type: 'button', class: 'fy-find', onclick: () => discover(null) }, icon('travel_explore'), h('span', null, 'Find a movie, show, album or book'))),
                d.Offline && h('p', { class: 'fy-note', role: 'status' }, 'Some recommendations are missing because TheMovieDb can\'t be reached right now.'),
                first.map(row)));
            if (rest.length) native.after(h('div', { class: 'fy' }, rest.map(row)));
            marks();
        } catch (_) {
            // Leave Jellyfin's own home page as it is, and try again later.
            data = { Rows: [], CanDiscover: false }; dataFor = user(); loadedAt = Date.now() - 9 * 60e3;
        } finally { drawing = false; }
    }

    document.head.append(h('style', null, css));
    let queued = false;
    const soon = () => { if (queued) return; queued = true; setTimeout(() => { queued = false; draw(); }, 150); };
    new MutationObserver(soon).observe(document.body, { childList: true, subtree: true });
    window.addEventListener('hashchange', soon);
    soon();
})();
