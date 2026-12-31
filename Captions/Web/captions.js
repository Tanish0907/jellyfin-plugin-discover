// Adds a Captions button to title pages and to the player.
(() => {
    if (window.captionsPlugin) return;
    window.captionsPlugin = true;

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
    const wait = ms => new Promise(r => setTimeout(r, ms));
    const api = () => window.ApiClient;
    const user = () => { try { return api() && api().getCurrentUserId(); } catch (_) { return null; } };
    const LANGS = 'eng hin ara ben bos bul cat ces dan deu ell est fas fin fra heb hrv hun ind isl ita jpn kan khm kor lav lit mal mar mkd msa nld nor pan pol por ron rus sin slk slv spa sqi srp swe tam tel tha tur ukr urd vie zho'.split(' ');
    const OLDER = { chi: 'zho', cze: 'ces', dut: 'nld', fre: 'fra', ger: 'deu', gre: 'ell', rum: 'ron', slo: 'slk', per: 'fas', may: 'msa', alb: 'sqi', ice: 'isl', mac: 'mkd' };
    let names; try { names = new Intl.DisplayNames([navigator.language, 'en'], { type: 'language' }); } catch (_) { /* codes will do */ }
    const label = c => { try { return names.of(c); } catch (_) { return c; } };

    const css = `
.cp-over{position:fixed;inset:0;z-index:1300;display:grid;place-items:center;padding:1em;background:rgba(0,0,0,.6)}
.cp,.cp *{box-sizing:border-box}
.cp{display:flex;flex-direction:column;width:min(40em,100%);max-height:min(84vh,46em);background:#1a1a1d;color:#f4f4f4;border-radius:.7em;box-shadow:0 1.2em 4em rgba(0,0,0,.6);overflow:hidden}
.cp button,.cp select{font:inherit;color:inherit}
.cp button{cursor:pointer}.cp button:disabled{cursor:default;opacity:.55}
.cp :focus-visible{outline:2px solid #fff;outline-offset:2px}
.cp header{display:flex;align-items:center;gap:1em;padding:1.1em 1.3em .6em}
.cp header div{flex:1;min-width:0}
.cp h2{margin:0;font-size:1.3em;font-weight:700}
.cp header p{margin:.15em 0 0;color:rgba(255,255,255,.7);white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.cp-x{display:flex;background:none;border:0;border-radius:50%;padding:.45em}
.cp-x:hover{background:rgba(255,255,255,.12)}
.cp-bar{display:flex;flex-wrap:wrap;align-items:center;gap:.8em;padding:.5em 1.3em 1em}
.cp-bar label{display:flex;align-items:center;gap:.7em}
.cp select{background:#2b2b30;border:1px solid rgba(255,255,255,.18);border-radius:.4em;padding:.55em .8em}
.cp-main{border:0;border-radius:.4em;padding:.62em 1.3em;font-weight:700;background:#fff;color:#111!important}
.cp-main:hover:not(:disabled){background:#ddd}
.cp-say{padding:0 1.3em 1em;margin:0;line-height:1.5;color:rgba(255,255,255,.82)}
.cp-say:empty{display:none}.cp-say.bad{color:#ffb4ab}.cp-say.good{color:#7ddf9a}
.cp ul{margin:0;padding:0 .7em .8em;list-style:none;overflow-y:auto;overscroll-behavior:contain}
.cp li button{display:flex;align-items:center;gap:.8em;width:100%;text-align:left;background:none;border:0;border-radius:.45em;padding:.7em .6em}
.cp li button:hover:not(:disabled){background:rgba(255,255,255,.09)}
.cp li b{display:block;font-weight:500;overflow-wrap:anywhere;line-height:1.35}
.cp li span.n{flex:1;min-width:0}
.cp li small{color:rgba(255,255,255,.68);font-size:.88em}
.cp li small em{font-style:normal;color:#7ddf9a;font-weight:600}
@media(max-width:600px){.cp-over{padding:0;place-items:end stretch}.cp{width:100%;border-radius:.9em .9em 0 0;max-height:88vh}}`;

    const errorText = async e => {
        try { const j = await e.json(); if (j.Message) return j.Message; } catch (_) { /* not from the plugin */ }
        return e && e.status === 403 ? 'You don\'t have permission to add captions. Ask the owner of this server.' : 'That didn\'t work. Check the connection to Jellyfin and try again.';
    };
    const call = (type, path, query) => api().ajax({ type, url: api().getUrl('Captions/' + path, query), dataType: 'json' });

    let allowed = null, allowedFor = null, me = null;
    async function may() {
        const id = user();
        if (!id) return false;
        if (allowedFor !== id) {
            allowedFor = id; allowed = null;
            try { me = await api().getUser(id); allowed = !!(me.Policy.IsAdministrator || me.Policy.EnableSubtitleManagement); }
            catch (_) { allowedFor = null; return false; }
        }
        return allowed;
    }
    const language = () => {
        const saved = localStorage.getItem('captions-language');
        const own = me && me.Configuration && me.Configuration.SubtitleLanguagePreference;
        const pick = saved || OLDER[own] || own;
        return LANGS.includes(pick) ? pick : 'eng';
    };

    const session = async () => (await api().getSessions({ deviceId: api().deviceId() })).find(s => s.UserId === user());
    const captionsOf = item => ((item.MediaStreams || (item.MediaSources && item.MediaSources[0] && item.MediaSources[0].MediaStreams)) || []).filter(s => s.Type === 'Subtitle');
    const audioOf = item => ((item.MediaSources && item.MediaSources[0] && item.MediaSources[0].MediaStreams) || item.MediaStreams || []).filter(s => s.Type === 'Audio');
    const file = s => s.Path || s.Index + '|' + s.Language + '|' + s.DisplayTitle;

    // ---- The window ----
    let open = null;
    function close() {
        if (!open) return;
        const o = open; open = null;
        document.removeEventListener('keydown', o.keys, true);
        o.box.remove();
        if (o.resume) { const v = document.querySelector('video'); if (v && v.paused) v.play().catch(() => {}); }
        if (o.from && o.from.isConnected) o.from.focus({ preventScroll: true });
    }

    async function show(item, playing) {
        if (open) return;
        const many = item.Type === 'Series' || item.Type === 'Season';
        const title = item.Type === 'Episode' ? `${item.SeriesName} · S${item.ParentIndexNumber}:E${item.IndexNumber} · ${item.Name}` : item.Type === 'Season' ? `${item.SeriesName} · ${item.Name}` : item.Name;
        const video = playing && document.querySelector('video');
        const say = h('p', { class: 'cp-say', role: 'status' });
        const list = h('ul');
        const pick = h('select', { onchange: () => { localStorage.setItem('captions-language', pick.value); search(); } },
            LANGS.map(c => [c, label(c)]).sort((a, b) => a[1].localeCompare(b[1])).map(([c, n]) => h('option', { value: c, selected: c === language() }, n)));
        const main = h('button', { class: 'cp-main', type: 'button', disabled: !many, onclick: () => many ? all() : add(results[0]) }, many ? 'Get captions for every episode' : 'Get the best match');
        const shut = h('button', { class: 'cp-x', type: 'button', 'aria-label': 'Close', title: 'Close', onclick: close }, icon('close'));
        const panel = h('div', { class: 'cp', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Captions' },
            h('header', null, h('div', null, h('h2', null, 'Captions'), h('p', null, title)), shut),
            h('div', { class: 'cp-bar' }, h('label', null, 'Language', pick), main), say, list);
        const box = h('div', { class: 'cp-over', onmousedown: e => { if (e.target === box) close(); } }, panel);
        for (const t of ['click', 'mousedown', 'pointerdown', 'pointerup', 'touchstart', 'touchend', 'dblclick', 'wheel']) box.addEventListener(t, e => e.stopPropagation(), { passive: true });
        const keys = e => {
            // The player has its own keys, such as Space to pause. They must not work while this is open.
            e.stopPropagation();
            if (e.key === 'Escape') { e.preventDefault(); close(); return; }
            if (e.key !== 'Tab') return;
            const f = [...panel.querySelectorAll('button:not(:disabled),select')];
            const first = f[0], last = f[f.length - 1];
            if (!panel.contains(document.activeElement)) { e.preventDefault(); first.focus(); }
            else if (e.shiftKey ? document.activeElement === first : document.activeElement === last) { e.preventDefault(); (e.shiftKey ? last : first).focus(); }
        };
        const mine = open = { box, keys, from: document.activeElement, resume: !!(video && !video.paused) };
        if (mine.resume) video.pause();
        document.body.append(box);
        document.addEventListener('keydown', keys, true);
        pick.focus();
        const tell = (text, kind) => { say.className = 'cp-say' + (kind ? ' ' + kind : ''); say.textContent = text; };
        const busy = on => { for (const b of panel.querySelectorAll('.cp-main,li button,select')) b.disabled = on; };
        let results = [], turn = 0;

        async function search() {
            if (many) { tell('Episodes that already have captions in this language are left alone.'); return; }
            const t = ++turn;
            results = []; list.replaceChildren(); main.disabled = true;
            tell('Searching…');
            try {
                const r = await call('GET', 'Search/' + item.Id, { language: pick.value });
                if (t !== turn || open !== mine) return;
                results = r.Results;
                const lang = label(pick.value);
                if (!results.length) { tell(`No ${lang} captions were found for this title. Try another language.`); return; }
                main.disabled = false;
                tell(r.Has ? `This title already has ${lang} captions. You can add others if those don't fit.` : '');
                list.replaceChildren(...results.map(x => h('li', null, h('button', { type: 'button', onclick: () => add(x) }, h('span', { class: 'n' },
                    h('b', null, x.Name), h('small', null, x.Exact ? h('em', null, 'Made for your file') : null,
                        [x.Exact && ' ', x.HearingImpaired && 'With sound descriptions', x.Forced && 'Foreign parts only', x.Format !== 'srt' && x.Format.toUpperCase()].filter(Boolean).join(' · '))), icon('download')))));
            } catch (e) { if (t === turn && open === mine) tell(await errorText(e), 'bad'); }
        }

        async function add(x) {
            busy(true); tell('Adding captions…');
            try {
                const old = await api().getItem(user(), item.Id);
                const before = new Set(captionsOf(old).map(file));
                await call('POST', 'Add/' + item.Id, { language: pick.value, id: x.Id });
                // Jellyfin needs a moment to notice the new file.
                let fresh = null, now = null;
                for (let i = 0; i < 40 && !fresh; i++) { await wait(500); now = await api().getItem(user(), item.Id); fresh = captionsOf(now).find(s => !before.has(file(s))); }
                if (open !== mine) return;
                if (!fresh) { busy(false); tell('Captions were saved, but Jellyfin hasn\'t picked them up yet. They\'ll be there the next time you play this.', 'good'); return; }
                if (playing) { mine.resume = false; close(); replay(item, old, now, fresh.Index); return; }
                busy(false);
                tell('Captions added. Press Play to watch with them on.', 'good');
                lists(document.querySelector('.itemDetailPage:not(.hide)'), now, fresh.Index, -1);
            } catch (e) { if (open === mine) { busy(false); tell(await errorText(e), 'bad'); } }
        }

        async function all() {
            busy(true); tell('Finding episodes…');
            let added = 0, had = 0, none = 0, failed = 0;
            try {
                const q = { UserId: user(), IsMissing: false };
                if (item.Type === 'Season') q.SeasonId = item.Id;
                const eps = (await api().getEpisodes(item.Type === 'Season' ? item.SeriesId : item.Id, q)).Items.filter(e => e.LocationType !== 'Virtual');
                let row = 0;
                for (let i = 0; i < eps.length; i++) {
                    if (open !== mine) return; // closing the window stops it
                    tell(`Episode ${i + 1} of ${eps.length}…`);
                    try {
                        const r = (await call('POST', 'Best/' + eps[i].Id, { language: pick.value })).Result;
                        if (r === 'added') added++; else if (r === 'had') had++; else none++;
                        row = 0;
                        if (r === 'added') await wait(300);
                    } catch (e) { failed++; if (++row === 3) { failed += eps.length - i - 1; break; } }
                }
                const parts = [`${added} added`, had && `${had} already had them`, none && `${none} not found`, failed && `${failed} failed. Try those again later`].filter(Boolean);
                tell(eps.length ? parts.join(', ') + '.' : 'There are no episodes here yet.', failed ? 'bad' : 'good');
            } catch (e) { tell(await errorText(e), 'bad'); }
            busy(false);
        }
        search();
    }

    const until = async (test, ms) => { for (const end = Date.now() + ms; Date.now() < end; await wait(100)) { const r = test(); if (r) return r; } return null; };

    /**
     * Starts the same video again at the same moment, now with the new captions on. Jellyfin's player only learns about new
     * captions when a video starts, and offers no way to do that from outside, so this goes by way of the title page.
     */
    async function replay(item, old, now, index) {
        try {
            const state = (await session()).PlayState;
            const at = (state.PositionTicks || 0) / 1e7;
            const voice = audioOf(old).findIndex(a => a.Index === state.AudioStreamIndex);
            location.hash = '#/details?id=' + item.Id;
            const ready = await until(() => {
                const page = document.querySelector('.itemDetailPage:not(.hide)');
                const list = page && page.querySelector('.selectSubtitles');
                const go = page && [...page.querySelectorAll('.mainDetailButtons .btnPlay')].find(b => b.offsetParent);
                return go && !document.querySelector('video') && list && list.options.length && { page, go };
            }, 12000);
            if (!ready) return;
            await wait(400); // the page may still be filling in its lists
            lists(ready.page, now, index, voice);
            ready.go.click();
            const v = await until(() => { const x = document.querySelector('video'); return x && x.duration && !x.paused && x.currentTime > 0 && x; }, 20000);
            const bar = document.querySelector('.osdPositionSlider');
            if (!v || !bar || !item.RunTimeTicks) return;
            // Jellyfin resumes by itself, except near the start and end of a video.
            const here = ((await session()).PlayState.PositionTicks || 0) / 1e7;
            if (Math.abs(here - at) > 15) { bar.value = at / (item.RunTimeTicks / 1e7) * 100; bar.dispatchEvent(new Event('change', { bubbles: true })); }
        } catch (_) { /* the title page is open by now, with the captions in its list */ }
    }

    /**
     * Puts the tracks as they are now in the title page's lists. The page remembers an older copy for a while, and new
     * captions also change the numbers of the other tracks.
     */
    function lists(page, item, subtitle, voice) {
        const fill = (name, streams, chosen, off) => {
            const list = page && page.querySelector('.select' + name);
            if (!list || !streams.length) return;
            const at = chosen >= 0 ? chosen : Math.max(0, list.selectedIndex);
            list.replaceChildren(...(off ? [h('option', { value: -1 }, off)] : []), ...streams.map(s => h('option', { value: s.Index }, s.DisplayTitle || s.Language || String(s.Index))));
            list.selectedIndex = Math.min(at, list.options.length - 1);
            list.disabled = list.options.length < 2;
            const around = page.querySelector(`.select${name}Container`);
            if (around) around.classList.remove('hide');
        };
        const subs = captionsOf(item), off = page && page.querySelector('.selectSubtitles option[value="-1"]');
        fill('Audio', audioOf(item), voice);
        fill('Subtitles', subs, subs.findIndex(s => s.Index === subtitle) + 1, off ? off.textContent : 'Off');
    }

    // ---- The buttons ----
    const KINDS = ['Movie', 'Episode', 'Series', 'Season'];
    async function titlePage() {
        const page = document.querySelector('.itemDetailPage:not(.hide)');
        const row = page && page.querySelector('.mainDetailButtons');
        const id = new URLSearchParams(location.hash.split('?')[1]).get('id');
        if (!row || !id || row.dataset.captions === id) return;
        row.dataset.captions = id;
        for (const b of row.querySelectorAll('.cp-btn')) b.remove();
        try {
            if (!await may()) return;
            const item = await api().getItem(user(), id);
            if (row.dataset.captions !== id || !KINDS.includes(item.Type) || item.LocationType === 'Virtual' || item.LocationType === 'Remote' || item.SourceType === 'Channel') return;
            const b = h('button', { type: 'button', class: 'button-flat detailButton emby-button cp-btn', title: 'Captions', 'aria-label': 'Captions', onclick: () => show(item, false) }, h('div', { class: 'detailButton-content' }, h('span', { class: 'material-icons detailButton-icon closed_caption', 'aria-hidden': 'true' })));
            const more = row.querySelector('.btnMoreCommands');
            if (more) more.before(b); else row.append(b);
        } catch (_) { delete row.dataset.captions; }
    }

    async function player() {
        const at = document.querySelector('.videoOsdBottom .btnSubtitles');
        if (!at || at.parentNode.querySelector('.cp-find')) return;
        const b = h('button', { type: 'button', class: 'cp-find autoSize paper-icon-button-light', title: 'Find captions', 'aria-label': 'Find captions', onclick: async () => {
            try {
                const now = (await session()).NowPlayingItem;
                const item = await api().getItem(user(), now.Id);
                if (!['Movie', 'Episode'].includes(item.Type) || item.SourceType === 'Channel') throw new Error();
                show(item, true);
            } catch (_) { b.title = 'Captions can only be added to movies and shows in your library'; if (window.Dashboard && Dashboard.alert) Dashboard.alert(b.title + '.'); }
        } }, h('span', { class: 'xlargePaperIconButton material-icons subtitles', 'aria-hidden': 'true' }));
        at.after(b);
        b.hidden = true;
        b.hidden = !await may();
    }

    document.head.append(h('style', null, css));
    let queued = false;
    const soon = () => { if (queued) return; queued = true; setTimeout(() => { queued = false; if (!user()) return; titlePage(); player(); }, 150); };
    new MutationObserver(soon).observe(document.body, { childList: true, subtree: true });
    window.addEventListener('hashchange', () => { if (open) close(); soon(); });
    soon();
})();
