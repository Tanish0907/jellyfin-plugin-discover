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
.fy-hero{position:relative;height:clamp(440px,min(84vh,54vw),900px);margin-bottom:1.5em;overflow:hidden}
.fy-slide{position:absolute;inset:0;opacity:0;visibility:hidden;transition:opacity .9s ease,visibility 0s .9s}
.fy-slide.on{opacity:1;visibility:visible;transition:opacity .9s ease}
.fy-slide>img{position:absolute;inset:0;width:100%;height:calc(100% - 3px);object-fit:cover;object-position:center 20%}
.fy-slide::after{content:"";position:absolute;inset:0;background:linear-gradient(transparent 50%,var(--bg) 97%),linear-gradient(90deg,rgba(0,0,0,.78),rgba(0,0,0,.35) 42%,transparent 68%)}
.fy{--bg:var(--jf-palette-background-default,#101010)}
.fy-info{position:absolute;z-index:1;left:3.3%;bottom:16%;width:min(39em,58%);text-shadow:0 1px 10px rgba(0,0,0,.6)}
.fy-info h2{margin:0 0 .35em;font-size:clamp(2em,4.6vw,4em);line-height:1.04;font-weight:800;letter-spacing:-.02em;text-wrap:balance}
.fy-info .logo{display:block;max-width:min(27em,100%);max-height:clamp(90px,19vh,190px);object-fit:contain;object-position:left bottom;filter:drop-shadow(0 2px 12px rgba(0,0,0,.55))}
.fy-facts{display:flex;flex-wrap:wrap;gap:.2em 1em;margin:0 0 .7em;font-weight:600}
.fy-facts .good{color:#46d369}
.fy-info p{margin:0 0 1.3em;line-height:1.5;font-size:1.08em;display:-webkit-box;-webkit-line-clamp:3;-webkit-box-orient:vertical;overflow:hidden}
.fy-acts{display:flex;flex-wrap:wrap;gap:.7em}
.fy-acts button{display:inline-flex;align-items:center;gap:.5em;border:0;border-radius:.35em;padding:.72em 1.5em;font-weight:700;font-size:1.05em;background:rgba(110,110,112,.72);color:#fff}
.fy-acts button:hover{background:rgba(110,110,112,.48)}
.fy-acts button.main{background:#fff;color:#111}
.fy-acts button.main:hover{background:rgba(255,255,255,.8)}
.fy-dots{position:absolute;z-index:2;right:3.3%;bottom:calc(16% + .4em);display:flex}
.fy-dots button{background:none;border:0;padding:.9em .3em}
.fy-dots i{display:block;width:1.5em;height:3px;border-radius:2px;background:rgba(255,255,255,.4);transition:background .2s}
.fy-dots button:hover i{background:rgba(255,255,255,.75)}
.fy-dots [aria-current=true] i{background:#fff}
.fy-hero+.fy-row{position:relative;z-index:2;margin-top:-4.6em}
.fy-wait .fy-hero{background:rgba(255,255,255,.04);animation:fy-wait 1.6s ease-in-out infinite alternate}
@keyframes fy-wait{from{opacity:.45}to{opacity:1}}
.fy-nav{order:-1;display:inline-flex;align-items:center;gap:.5em;font:inherit;font-size:.95em;color:#fff;cursor:pointer;background:rgba(255,255,255,.12);border:0;border-radius:2em;padding:.5em 1.1em .5em .8em;margin-right:.5em;white-space:nowrap}
.fy-nav:hover{background:rgba(255,255,255,.22)}
.fy-nav:focus-visible{outline:2px solid #fff;outline-offset:2px}
.fy-nav .material-icons{font-size:1.35em}
@media(max-width:760px){
.fy-hero{height:min(74vh,600px)}
.fy-slide::after{background:linear-gradient(transparent 22%,rgba(0,0,0,.45) 55%,var(--bg) 97%)}
.fy-info{left:1.2em;right:1.2em;width:auto;bottom:4.2em;text-align:center}
.fy-info .logo{margin:0 auto;object-position:center bottom;max-width:78%;max-height:110px}
.fy-facts,.fy-acts{justify-content:center}
.fy-info p{-webkit-line-clamp:2;margin-bottom:1em}
.fy-acts button{padding:.7em 1.1em;font-size:1em}
.fy-dots{left:0;right:0;bottom:1em;justify-content:center}
.fy-hero+.fy-row{margin-top:0}
.fy-nav{padding:.5em;background:none;margin:0}.fy-nav span:last-child{display:none}.fy-nav .material-icons{font-size:24px}
}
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
@media(prefers-reduced-motion:reduce){.fy *{transition:none!important;animation:none!important}}`;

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

    // ---- The banner ----
    async function play(id) {
        const from = location.hash;
        try {
            const mine = (await api().getSessions({ deviceId: api().deviceId() })).find(s => s.UserId === user());
            await api().sendPlayCommand(mine.Id, { ItemIds: id, PlayCommand: 'PlayNow' });
            // That goes over Jellyfin's live connection, which isn't always up, so check that it worked.
            for (let i = 0; i < 25; i++) { await new Promise(r => setTimeout(r, 200)); if (document.querySelector('video')) return; }
        } catch (_) { /* use the title's own page instead */ }
        if (location.hash === from) location.hash = '#/details?id=' + id;
    }

    const pic = p => /^https:/.test(p) ? p : api().getUrl(p.split('?')[0]) + '?' + p.split('?')[1];

    function banner(list) {
        const slides = list.map(x => {
            const name = h('h2', null, x.Name);
            const logo = x.Logo && h('h2', null, h('img', { class: 'logo', src: pic(x.Logo), alt: x.Name, onerror: () => logo.replaceWith(name) }));
            const acts = x.LibraryId
                ? [h('button', { type: 'button', class: 'main', onclick: () => play(x.LibraryId) }, icon('play_arrow'), 'Play'), h('button', { type: 'button', onclick: () => { location.hash = '#/details?id=' + x.LibraryId; } }, icon('info'), 'More info')]
                : [h('button', { type: 'button', class: 'main', onclick: () => discover(x) }, icon('play_arrow'), 'Stream or download')];
            return h('div', { class: 'fy-slide' }, h('img', { alt: '' }), h('div', { class: 'fy-info' }, logo || name,
                h('div', { class: 'fy-facts' }, x.Rating > 0 && h('span', { class: 'good' }, '★ ' + x.Rating.toFixed(1)), x.Year && h('span', null, String(x.Year)), h('span', null, x.Kind === 'series' ? 'Show' : 'Movie'), x.LibraryId && h('span', null, 'In your library')),
                x.Overview && h('p', null, x.Overview), h('div', { class: 'fy-acts' }, acts)));
        });
        const load = i => { const img = slides[i].firstChild; if (!img.src) img.src = pic(list[i].Backdrop); };
        const dots = list.length > 1 ? list.map((x, i) => h('button', { type: 'button', 'aria-label': 'Show ' + x.Name, onclick: () => { clearInterval(timer); go(i); } }, h('i'))) : [];
        let now = 0;
        const go = i => { now = i; load(i); load((i + 1) % list.length); slides.forEach((s, n) => s.classList.toggle('on', n === i)); dots.forEach((d, n) => d.setAttribute('aria-current', String(n === i))); };
        const box = h('section', { class: 'fy-hero', 'aria-label': 'Featured' }, slides, h('div', { class: 'fy-dots' }, dots));
        // Moves on by itself, unless someone is using it, can't see it, or asked for less motion.
        const timer = setInterval(() => {
            if (!box.isConnected) return clearInterval(timer);
            if (list.length < 2 || document.hidden || over || !box.offsetParent || box.matches(':hover,:focus-within') || window.scrollY > 250 || matchMedia('(prefers-reduced-motion:reduce)').matches) return;
            go((now + 1) % list.length);
        }, 9000);
        go(0);
        return box;
    }

    // Slides the banner up behind Jellyfin's top bar.
    function tuck() {
        const b = document.querySelector('#homeTab .fy-hero');
        if (!b || !b.offsetParent) return;
        const m = parseFloat(b.style.marginTop) || 0, top = b.getBoundingClientRect().top + window.scrollY - m;
        if (Math.abs(top + m) > 1) b.style.marginTop = -top + 'px';
    }

    // ---- Discover in the top bar, on every page ----
    let admin = null, adminFor = null;
    async function nav() {
        const id = user(), bar = document.querySelector('header.MuiAppBar-root .MuiToolbar-root'), there = document.querySelector('.fy-nav');
        if (!id || !bar || /^#\/(dashboard|configurationpage|login|video)/.test(location.hash)) { if (there) there.remove(); return; }
        if (adminFor !== id) { adminFor = id; admin = null; try { admin = (await api().getCurrentUser()).Policy.IsAdministrator; } catch (_) { adminFor = null; } return soon(); }
        if (!admin || there) { if (there && !admin) there.remove(); return; }
        const search = bar.querySelector('a[href*="/search"]'), group = search && search.parentElement;
        if (group) group.append(h('button', { type: 'button', class: 'fy-nav', title: 'Find something new', onclick: () => discover(null) }, icon('travel_explore'), h('span', null, 'Discover')));
    }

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
        const image = x.LibraryId ? api().getScaledImageUrl(x.LibraryId, { type: 'Primary', maxWidth: 340, quality: 90 }) : x.Poster;
        const art = h('span', { class: 'fy-art' }, image ? h('img', { src: image, alt: '', loading: 'lazy', onerror: e => e.target.replaceWith(h('span', { class: 'none' }, x.Name)) }) : h('span', { class: 'none' }, x.Name));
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
        const clear = () => tab.querySelectorAll(':scope > .fy').forEach(x => x.remove());
        try {
            // Hold the banner's place, so the page doesn't jump when it arrives.
            if (!fresh && !tab.querySelector(':scope > .fy')) { native.before(h('div', { class: 'fy fy-wait', 'aria-hidden': 'true' }, h('div', { class: 'fy-hero' }))); tuck(); }
            const d = await load();
            if (!d || !native.isConnected) return;
            clear();
            // The best row goes first, the rest after Jellyfin's own rows.
            const first = d.Rows.slice(0, 1), rest = d.Rows.slice(1);
            native.before(h('div', { class: 'fy' },
                d.Featured && d.Featured.length > 0 && banner(d.Featured), first.map(row),
                d.Offline && h('p', { class: 'fy-note', role: 'status' }, 'Some recommendations are missing because TheMovieDb can\'t be reached right now.')));
            if (rest.length) native.after(h('div', { class: 'fy' }, rest.map(row)));
            tuck();
            marks();
        } catch (_) {
            // Leave Jellyfin's own home page as it is, and try again later.
            clear();
            data = { Rows: [], CanDiscover: false }; dataFor = user(); loadedAt = Date.now() - 9 * 60e3;
        } finally { drawing = false; }
    }

    document.head.append(h('style', null, css));
    let queued = false;
    const soon = () => { if (queued) return; queued = true; setTimeout(() => { queued = false; nav(); draw(); tuck(); }, 150); };
    new MutationObserver(soon).observe(document.body, { childList: true, subtree: true });
    window.addEventListener('hashchange', soon);
    window.addEventListener('resize', soon);
    soon();
})();
