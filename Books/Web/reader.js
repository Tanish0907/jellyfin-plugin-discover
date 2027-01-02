// The reader: EPUB books, comics and PDFs, one piece at a time from the server.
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
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
const wait = ms => new Promise(r => setTimeout(r, ms));
const url = (p, q) => ApiClient.getUrl('BooksPlugin/' + p, q);
const calm = () => matchMedia('(prefers-reduced-motion:reduce)').matches;

const THEMES = {
    dark: { name: 'Dark', bg: '#16161a', fg: '#d6d3cd', ui: '#232329', link: '#8fb8ff' },
    black: { name: 'Black', bg: '#000', fg: '#b9b6b0', ui: '#17171a', link: '#8fb8ff' },
    sepia: { name: 'Sepia', bg: '#f3e9d5', fg: '#45341f', ui: '#e6d8bd', link: '#8a4b12' },
    light: { name: 'Light', bg: '#fff', fg: '#1d1d1f', ui: '#ececee', link: '#0b57d0' }
};
const FONTS = { book: ['Book’s own', ''], serif: ['Serif', 'Georgia,"Noto Serif","Noto Serif Devanagari",serif'], sans: ['Sans', '"Noto Sans","Noto Sans Devanagari",system-ui,sans-serif'], mono: ['Typewriter', '"Courier New","Noto Sans Mono",monospace'] };
const COLOURS = { yellow: 'rgba(255,213,0,.38)', green: 'rgba(80,200,120,.38)', blue: 'rgba(80,160,255,.38)', pink: 'rgba(255,105,160,.38)' };
const DEFAULTS = { theme: 'dark', font: 'serif', size: 20, line: 1.6, margin: 2, justify: false, flow: 'pages', columns: 'auto', animate: true, view: 'single', zoom: 1, invert: false, wpm: 230 };

const CSS_TEXT = `
.rd{position:fixed;inset:0;z-index:1300;background:var(--bg);color:var(--fg);display:flex;flex-direction:column;font-size:16px;line-height:1.4;user-select:none;-webkit-user-select:none;overflow:hidden}
.rd *{box-sizing:border-box}
.rd button{font:inherit;color:inherit;background:none;border:0;cursor:pointer;border-radius:.5em}
.rd button:disabled{opacity:.35;cursor:default}
.rd :focus-visible{outline:2px solid var(--jf-palette-primary-main,#e50914);outline-offset:2px}
.rd .ic{width:2.75em;height:2.75em;display:inline-flex;align-items:center;justify-content:center;flex:none}
.rd .ic:hover,.rd .ic[aria-pressed=true],.rd .ic[aria-expanded=true]{background:color-mix(in srgb,var(--fg) 14%,transparent)}
.rd .material-icons{font-size:1.45em}
.rd-bar{position:absolute;left:0;right:0;z-index:4;background:var(--ui);display:flex;align-items:center;gap:.2em;padding:.35em .6em;transition:transform .2s,visibility 0s;box-shadow:0 0 12px rgba(0,0,0,.25)}
.rd-top{top:0;padding-top:max(.35em,env(safe-area-inset-top))}
.rd-bot{bottom:0;flex-wrap:wrap;padding:.5em 1em max(.5em,env(safe-area-inset-bottom))}
.rd.bare .rd-bar{visibility:hidden;transition:transform .2s,visibility 0s .2s}
.rd.bare .rd-top{transform:translateY(-100%)}.rd.bare .rd-bot{transform:translateY(100%)}
.rd-name{flex:1;min-width:0;text-align:center;padding:0 .5em}
.rd-name b,.rd-name span{display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.rd-name span{font-size:.82em;opacity:.72}
.rd-bot input[type=range]{flex:1 1 100%;width:100%;height:1.6em;margin:0;accent-color:var(--jf-palette-primary-main,#e50914);cursor:pointer}
.rd-facts{display:flex;width:100%;gap:1em;font-size:.86em;font-variant-numeric:tabular-nums}
.rd-facts span{opacity:.8}.rd-facts span:first-child{flex:1;min-width:0;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.rd-stage{position:absolute;inset:0;overflow:hidden}
.rd-stage iframe{position:absolute;inset:0;width:100%;height:100%;border:0;background:var(--bg);opacity:0;transition:opacity .12s}
.rd-stage iframe.on{opacity:1}
.rd-foot{position:absolute;left:0;right:0;bottom:.45em;z-index:1;display:flex;justify-content:space-between;gap:2em;padding:0 1.4em;font-size:.76em;opacity:.55;pointer-events:none;font-variant-numeric:tabular-nums}
.rd-foot span{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.rd.scrolls .rd-foot{display:none}
.rd-mark{position:absolute;top:0;right:1.6em;z-index:2;color:var(--jf-palette-primary-main,#e50914);pointer-events:none}
.rd-mark .material-icons{font-size:2.1em;display:block;margin-top:-.16em}
.rd-side{position:absolute;z-index:5;top:0;bottom:0;right:0;width:min(25em,100%);background:var(--ui);box-shadow:-4px 0 24px rgba(0,0,0,.35);display:flex;flex-direction:column}
.rd-side.left{right:auto;left:0}
.rd-side header{display:flex;align-items:center;gap:.5em;padding:.5em .6em .5em 1.2em}
.rd-side h2{flex:1;margin:0;font-size:1.15em;font-weight:600}
.rd-side .in{overflow:auto;padding:.2em 1.2em 1.6em;flex:1;overscroll-behavior:contain}
.rd-tabs{display:flex;gap:.3em;padding:0 1.1em .6em}
.rd-tabs button,.rd-pick button{padding:.5em .85em;background:color-mix(in srgb,var(--fg) 9%,transparent)}
.rd-tabs button[aria-pressed=true],.rd-pick button[aria-pressed=true]{background:var(--fg);color:var(--ui)}
.rd-list{list-style:none;margin:0;padding:0}
.rd-list li{display:flex;align-items:center}
.rd-list li>button:first-child{flex:1;min-width:0;text-align:left;padding:.65em .6em;overflow-wrap:anywhere}
.rd-list li>button:hover{background:color-mix(in srgb,var(--fg) 9%,transparent)}
.rd-list [aria-current]{font-weight:700;color:var(--jf-palette-primary-main,#e50914)}
.rd-list small{display:block;opacity:.7;font-size:.8em}
.rd-list mark{background:rgba(255,213,0,.45);color:inherit}
.rd-list q{quotes:none;border-left:3px solid var(--c);padding-left:.6em;display:block}
.rd-set{margin:0 0 1.35em}.rd-set>span{display:block;font-size:.86em;opacity:.75;margin-bottom:.45em}
.rd-pick{display:flex;flex-wrap:wrap;gap:.4em}
.rd-pick .sw{border:2px solid transparent;min-width:5em}.rd-pick .sw[aria-pressed=true]{border-color:var(--jf-palette-primary-main,#e50914)}
.rd-step{display:flex;align-items:center;gap:.6em}.rd-step b{min-width:3.4em;text-align:center;font-weight:500}
.rd-step button{width:2.9em;height:2.5em;background:color-mix(in srgb,var(--fg) 9%,transparent)}
.rd-find{display:flex;gap:.4em;padding:0 1.1em .7em}
.rd-find input{flex:1;min-width:0;font:inherit;color:inherit;background:color-mix(in srgb,var(--fg) 9%,transparent);border:0;border-radius:.5em;padding:.6em .8em;user-select:text;-webkit-user-select:text}
.rd-pop{position:absolute;z-index:6;background:var(--ui);border-radius:.7em;box-shadow:0 4px 22px rgba(0,0,0,.45);display:flex;align-items:center;gap:.25em;padding:.35em}
.rd-pop .dot{width:2.3em;height:2.3em;padding:.35em}.rd-pop .dot i{display:block;width:100%;height:100%;border-radius:50%;background:var(--c)}
.rd-pop .tx{padding:.5em .7em}
.rd-msg{position:absolute;inset:0;z-index:3;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:1.1em;text-align:center;padding:2em}
.rd-msg h2{margin:0;font-size:1.5em}.rd-msg p{margin:0;max-width:32em;opacity:.8}
.rd-go{background:var(--jf-palette-primary-main,#e50914)!important;color:#fff!important;padding:.75em 1.4em;font-weight:600}
.rd-alt{background:color-mix(in srgb,var(--fg) 12%,transparent)!important;padding:.75em 1.4em}
.rd-acts{display:flex;gap:.7em;flex-wrap:wrap;justify-content:center}
.rd-pages{position:absolute;inset:0;overflow:auto;display:flex;overscroll-behavior:contain;outline:0}
.rd-pages .spread{margin:auto;display:flex;flex:none}
.rd-pages .spread>*{display:block;flex:none}
.rd-strip{position:absolute;inset:0;overflow-y:auto;overscroll-behavior:contain;outline:0}
.rd-strip>div{margin:0 auto;position:relative;background:color-mix(in srgb,var(--fg) 5%,transparent)}
.rd-strip>div>*{display:block;width:100%;height:auto}
.rd-inv canvas{filter:invert(.9) hue-rotate(180deg)}
.rd-toast{position:absolute;z-index:7;left:50%;bottom:6.5em;transform:translateX(-50%);background:var(--fg);color:var(--bg);padding:.6em 1.1em;border-radius:2em;pointer-events:none;white-space:nowrap}
.rd-wait{position:absolute;z-index:2;left:50%;top:50%;width:2.6em;height:2.6em;margin:-1.3em;border-radius:50%;border:3px solid color-mix(in srgb,var(--fg) 25%,transparent);border-top-color:var(--fg);animation:rdspin .8s linear infinite}
@keyframes rdspin{to{transform:rotate(1turn)}}
@media(max-width:640px){.rd-hide{display:none!important}.rd-bar{padding-left:.2em;padding-right:.2em}.rd-bot{padding-left:1em;padding-right:1em}}
@media(prefers-reduced-motion:reduce){.rd *{transition:none!important}}`;

// ---- EPUB: one chapter at a time in a frame, split into pages by CSS columns ----
class BookView {
    constructor(r) { this.r = r; this.c = -1; this.page = 0; this.pages = 1; this.turn = 0; this.ratio = null; }

    get info() { return this.r.info; }
    get set() { return this.r.set; }
    get scrolls() { return this.set.flow === 'scroll'; }

    start() {
        const total = this.info.Chapters.reduce((a, c) => a + c.Words, 0) || 1;
        let sum = 0;
        this.before = this.info.Chapters.map(c => { const b = sum; sum += c.Words; return b; });
        this.total = total;
        const index = new Map(this.info.Chapters.map((c, i) => [c.Href.toLowerCase(), i]));
        this.chapterOf = href => { const i = index.get(href.split('#')[0].toLowerCase()); return i === undefined ? -1 : i; };
        this.toc = this.info.Toc.map(t => ({ ...t, c: this.chapterOf(t.Href) })).filter(t => t.c >= 0);
        this.frame = h('iframe', { title: this.info.Title, sandbox: 'allow-same-origin allow-scripts' });
        this.r.stage.replaceChildren(this.frame);
        const s = this.info.State;
        return s.Chapter < 0 || (!s.Chapter && !s.Offset && s.Percent > 0) ? this.toPercent(s.Percent) : this.show(s.Chapter, { o: s.Offset });
    }

    stop() { this.turn++; if (this.watch) this.watch.disconnect(); this.frame.remove(); }

    src(name) { return url('File/' + this.info.Ticket + '/' + name.split('/').map(encodeURIComponent).join('/')); }

    /** where: {o: character}, {f: fraction}, {id: element}, or {end: true} */
    async show(c, where = {}) {
        c = clamp(c, 0, this.info.Chapters.length - 1);
        if (c === this.c && this.doc) { this.place(where); return this.moved(); }
        const mine = ++this.turn;
        this.r.popup(null);
        this.frame.classList.remove('on');
        const spin = setTimeout(() => this.r.busy(true), 350);
        try {
            await new Promise((ok, no) => {
                const t = setTimeout(() => no(new Error()), 30000);
                this.frame.onload = () => { clearTimeout(t); ok(); };
                this.frame.contentWindow.location.replace(this.src(this.info.Chapters[c].Href));
            });
            if (mine !== this.turn) return;
            const doc = this.frame.contentDocument;
            if (!doc || !doc.body || !doc.documentElement) throw new Error();
            // Nothing but this reader may change what the frame shows.
            this.frame.onload = () => { if (mine === this.turn) { const at = this.r.at ? this.r.at.offset : 0; this.c = -1; this.doc = null; if (!this.strayed) { this.strayed = true; this.show(c, { o: at }); } else this.r.fail('This chapter tried to open another page, so it was stopped.', null); } };
            this.c = c; this.doc = doc; this.win = this.frame.contentWindow;
            this.style = doc.createElementNS('http://www.w3.org/1999/xhtml', 'style');
            (doc.head || doc.documentElement).append(this.style);
            this.scalable(doc);
            this.listen(doc);
            this.index(doc);
            this.layout();
            // Fonts change where lines break, so measure again once they are in.
            if (doc.fonts) await Promise.race([doc.fonts.ready, wait(1500)]);
            if (mine !== this.turn) return;
            this.layout();
            this.place(where);
            this.paint();
            this.frame.classList.add('on');
            this.moved();
            // Have the next chapter ready.
            const n = this.info.Chapters[c + 1];
            if (n) fetch(this.src(n.Href)).catch(() => {});
        } catch (_) {
            if (mine === this.turn) this.r.fail('This chapter couldn’t be loaded. Check the connection to Jellyfin.', () => { this.c = -1; this.doc = null; this.show(c, where); });
        } finally { clearTimeout(spin); if (mine === this.turn) this.r.busy(false); }
    }

    /** Books often fix their text size in pixels, which would ignore the size chosen here. */
    scalable(doc) {
        const rem = v => String(v).replace(/^([\d.]+)(px|pt)$/, (_, n, u) => (n / (u === 'pt' ? 12 : 16)).toFixed(4) + 'rem');
        // Books that ask for straight edges follow the setting here instead.
        const even = s => { if (s && s.textAlign === 'justify') s.setProperty('text-align', 'var(--rd-edge)', s.getPropertyPriority('text-align')); };
        const walk = rules => { for (const x of rules) { if (x.cssRules) walk(x.cssRules); if (x.style && /px|pt/.test(x.style.fontSize)) x.style.fontSize = rem(x.style.fontSize); even(x.style); } };
        for (const s of doc.styleSheets) { try { walk(s.cssRules); } catch (_) { /* not readable */ } }
        doc.querySelectorAll('[style*="justify"]').forEach(e => even(e.style));
        doc.querySelectorAll('[style*="font-size"]').forEach(e => { if (/px|pt/.test(e.style.fontSize)) e.style.fontSize = rem(e.style.fontSize); });
    }

    /** Measures the book's normal text once, so that the same setting looks the same in every book. */
    measure() {
        if (this.ratio) return this.ratio;
        const n = {};
        let letters = 0;
        for (const e of [...this.doc.body.querySelectorAll('p,div,li,blockquote,span')].slice(0, 400)) {
            const own = [...e.childNodes].reduce((a, t) => a + (t.nodeType === 3 ? t.data.trim().length : 0), 0);
            if (!own) continue;
            const s = parseFloat(this.win.getComputedStyle(e).fontSize);
            n[s] = (n[s] || 0) + own; letters += own;
        }
        if (letters < 600) return 1;
        const size = +Object.entries(n).sort((a, b) => b[1] - a[1])[0][0];
        return this.ratio = clamp(16 / size, .5, 2);
    }

    layout() {
        const s = this.set, t = THEMES[s.theme], W = this.frame.clientWidth, H = this.frame.clientHeight;
        if (!W || !H) return;
        const font = FONTS[s.font][1], side = Math.round(clamp(W * [.025, .045, .07, .11, .16][s.margin], 14, 320));
        const two = !this.scrolls && (s.columns === 'two' || (s.columns === 'auto' && W > 1150 && W > H));
        // Long lines are hard to follow, so wide windows get wider margins.
        const most = s.size * 40, room = W - side * 2, pad = two ? side : Math.max(side, Math.round((W - Math.min(room, most)) / 2));
        const gap = pad * 2, col = two ? Math.floor((W - gap * 2) / 2) : W - gap, top = 42, bottom = 42;
        const common = `
html{--rd-edge:${s.justify ? 'justify' : 'start'};font-size:16px!important;background:${t.bg}!important;color:${t.fg}!important;-webkit-text-size-adjust:none;text-size-adjust:none}
body{background:transparent!important;color:${t.fg}!important;min-width:0!important;max-width:none!important;position:static!important;float:none!important}
body *{color:inherit!important;background-color:transparent!important;max-width:100%!important}
body :is(p,li,blockquote,dd,div,span){line-height:${s.line}!important}
${font ? `body,body :not(pre,code,pre *,code *){font-family:${font}!important}` : ''}
body :is(p,li,blockquote,dd){text-align:${s.justify ? 'justify' : 'start'};hyphens:${s.justify ? 'auto' : 'manual'};-webkit-hyphens:${s.justify ? 'auto' : 'manual'};overflow-wrap:break-word;widows:2;orphans:2}
a[href]{color:${t.link}!important;text-decoration:none}
img,svg,video{object-fit:contain;break-inside:avoid;height:auto}
::selection{background:rgba(120,160,255,.45)}
pre{white-space:pre-wrap!important}table{font-size:.85em}
${Object.entries(COLOURS).map(([k, v]) => `::highlight(rd-${k}){background-color:${v}}`).join('')}::highlight(rd-found){background-color:rgba(255,150,0,.65)}`;
        this.style.textContent = common;
        const size = s.size * this.measure();
        this.stride = W; this.H = H; this.n = two ? 2 : 1; this.pitch = col + gap;
        this.style.textContent = common + `html{font-size:${size}px!important}` + (this.scrolls
            ? `html{height:auto!important;overflow:hidden auto!important}body{margin:0!important;padding:${top}px ${pad}px 90px!important;height:auto!important;width:auto!important}img,svg,video{max-height:${H - 60}px!important}`
            : `html{height:100%!important;margin:0!important;padding:0!important;overflow:hidden!important}
body{margin:0!important;padding:${top}px ${pad}px ${bottom}px!important;width:${W}px!important;height:${H}px!important;column-width:${col}px!important;column-gap:${gap}px!important;column-count:auto!important;column-fill:auto!important;box-sizing:border-box!important;will-change:transform}
img,svg,video{max-height:${H - top - bottom - 4}px!important}`);
        this.rtl = this.win.getComputedStyle(this.doc.body).direction === 'rtl';
        this.r.root.classList.toggle('scrolls', this.scrolls);
        if (this.scrolls) { this.doc.body.style.transform = ''; this.pages = 1; return; }
        this.pages = Math.max(1, Math.ceil(Math.round((this.doc.body.scrollWidth + pad) / this.pitch) / this.n));
        // Empty space at the end of a chapter can count as a page.
        const last = this.spot(Math.max(0, this.length - 1));
        if (last !== null && this.pages > 1 && !this.doc.body.querySelector('img,svg,video')) this.pages = clamp(last + 1, 1, this.pages);
        this.page = clamp(this.page, 0, this.pages - 1);
        this.shift(false);
    }

    shift(smooth) {
        const b = this.doc.body;
        b.style.transition = smooth && this.set.animate && !calm() ? 'transform .22s ease-out' : 'none';
        b.style.transform = `translateX(${(this.rtl ? 1 : -1) * this.page * this.stride}px)`;
    }

    // ---- Places are counted in characters, so they stay right when the text size changes ----
    index(doc) {
        this.nodes = []; this.length = 0;
        const w = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT);
        while (w.nextNode()) { const n = w.currentNode; if (n.data.length && !/^(style|script)$/i.test(n.parentNode.localName)) { this.nodes.push([n, this.length]); this.length += n.data.length; } }
    }

    at(o) {
        if (!this.nodes.length) return null;
        let a = 0, b = this.nodes.length - 1;
        while (a < b) { const m = (a + b + 1) >> 1; if (this.nodes[m][1] <= o) a = m; else b = m - 1; }
        const [n, s] = this.nodes[a];
        return [n, clamp(o - s, 0, n.data.length)];
    }

    range(s, e) {
        const a = this.at(s), b = this.at(Math.max(s, e - 1));
        if (!a || !b) return null;
        const r = this.doc.createRange();
        try { r.setStart(a[0], a[1]); r.setEnd(b[0], Math.min(b[1] + 1, b[0].data.length)); return r; } catch (_) { return null; }
    }

    offsetOf(node, off) {
        if (node.nodeType !== 3) {
            const next = node.childNodes[off];
            const i = this.nodes.findIndex(([n]) => next ? next === n || next.contains(n) || (next.compareDocumentPosition(n) & 4) : node.compareDocumentPosition(n) & 4 && !node.contains(n));
            return i < 0 ? this.length : this.nodes[i][1];
        }
        const x = this.nodes.find(([n]) => n === node);
        return x ? x[1] + off : 0;
    }

    box(node, i) {
        const r = this.doc.createRange();
        r.setStart(node, Math.min(i, Math.max(0, node.data.length - 1))); r.setEnd(node, Math.min(i + 1, node.data.length));
        const b = r.getClientRects()[0];
        return b && (b.width || b.height) ? b : null;
    }

    /** Distance of a character from the start of the chapter: pages sideways, or pixels down when scrolling. */
    along(b) {
        if (this.scrolls) return b.top + this.win.scrollY;
        // Measured against the text itself, so a page turn in progress doesn't matter.
        const o = this.doc.body.getBoundingClientRect();
        return (this.rtl ? o.right - b.right : b.left - o.left) + 1;
    }

    spot(o) {
        const p = this.at(o);
        if (!p) return null;
        let k = this.nodes.findIndex(([n]) => n === p[0]), b = this.box(p[0], p[1]);
        // White space between paragraphs has no place of its own; take what follows, then what came before.
        for (let i = k + 1; !b && i < Math.min(k + 12, this.nodes.length); i++) b = this.box(this.nodes[i][0], 0);
        for (let i = k - 1; !b && i >= Math.max(0, k - 12); i--) b = this.box(this.nodes[i][0], Math.max(0, this.nodes[i][0].data.trimEnd().length - 1));
        if (!b) return null;
        return this.scrolls ? this.along(b) : Math.floor(this.along(b) / this.stride);
    }

    /** First character on the page being shown. */
    offset() {
        const from = this.scrolls ? this.win.scrollY + 20 : this.page * this.stride;
        let a = 0, b = this.nodes.length - 1, hit = null;
        const end = i => { const n = this.nodes[i][0]; const len = n.data.trimEnd().length; return len ? this.box(n, len - 1) : null; };
        while (a <= b) {
            const m = (a + b) >> 1; let i = m, x = null;
            while (i <= b && !(x = end(i))) i++;
            if (!x) { b = m - 1; continue; }
            if (this.along(x) >= from) { hit = i; b = m - 1; } else a = i + 1;
        }
        if (hit === null) return Math.max(0, this.length - 1);
        const [n, s] = this.nodes[hit];
        let lo = 0, hi = n.data.length - 1;
        while (lo < hi) { const m = (lo + hi) >> 1, x = this.box(n, m); if (x && this.along(x) >= from) hi = m; else lo = m + 1; }
        return s + lo;
    }

    place(w) {
        const H = this.H;
        if (this.scrolls) {
            const max = this.doc.documentElement.scrollHeight - H;
            let y = 0;
            if (w.end) y = max; else if (w.f !== undefined) y = w.f * max;
            else if (w.id) { const e = this.element(w.id); y = e ? e.getBoundingClientRect().top + this.win.scrollY - 30 : 0; }
            else if (w.o) y = (this.spot(w.o) || 0) - 30;
            this.win.scrollTo(0, clamp(y, 0, Math.max(0, max)));
            return;
        }
        let p = 0;
        if (w.end) p = this.pages - 1; else if (w.f !== undefined) p = Math.floor(w.f * this.pages);
        else if (w.id) { const e = this.element(w.id), b = e && (e.getClientRects()[0] || e.getBoundingClientRect()); p = b ? Math.floor(this.along(b) / this.stride) : 0; }
        else if (w.o) p = this.spot(w.o) || 0;
        this.page = clamp(p, 0, this.pages - 1);
        this.shift(false);
    }

    element(id) { return this.doc.getElementById(id) || this.doc.getElementsByName(id)[0]; }

    frac() {
        if (this.scrolls) { const max = this.doc.documentElement.scrollHeight - this.H; return max < 4 ? 1 : clamp(this.win.scrollY / max, 0, 1); }
        return this.page / this.pages;
    }

    atEnd() { return this.scrolls ? this.frac() > .995 : this.page >= this.pages - 1; }

    async move(d) {
        if (!this.doc || this.frame.className !== 'on') return;
        this.r.popup(null);
        if (this.scrolls) {
            if (d > 0 && this.atEnd()) return this.chapter(1);
            if (d < 0 && this.win.scrollY < 2) return this.chapter(-1);
            return this.win.scrollBy({ top: d * (this.H - 80), behavior: this.set.animate && !calm() ? 'smooth' : 'auto' });
        }
        const p = this.page + d;
        if (p >= this.pages) return this.chapter(1);
        if (p < 0) return this.chapter(-1);
        this.r.pace(d > 0 ? this.info.Chapters[this.c].Words / this.pages : 0);
        this.page = p; this.shift(true); this.moved();
    }

    chapter(d, top) {
        const c = this.c + d;
        if (c >= this.info.Chapters.length) return this.r.finished();
        if (c < 0) return;
        return this.show(c, d < 0 && !top ? { end: true } : {});
    }

    percent() {
        const words = this.info.Chapters[this.c].Words;
        if (this.c === this.info.Chapters.length - 1 && this.atEnd()) return 1;
        return clamp((this.before[this.c] + words * this.frac()) / this.total, 0, 1);
    }

    toPercent(p) {
        const w = p * this.total;
        let c = 0;
        while (c + 1 < this.info.Chapters.length && this.before[c + 1] <= w) c++;
        const own = this.info.Chapters[c].Words;
        return this.show(c, { f: own ? clamp((w - this.before[c]) / own, 0, .9999) : 0 });
    }

    /** The contents entry this page falls under. Several can sit in one file. */
    entry() {
        let best = null;
        for (const t of this.toc) {
            if (t.c > this.c) continue;
            if (t.c === this.c && t.Href.includes('#')) {
                const e = this.doc && this.element(t.Href.split('#')[1]), b = e && (e.getClientRects()[0] || e.getBoundingClientRect());
                if (b && this.along(b) >= (this.scrolls ? this.win.scrollY + this.H : (this.page + 1) * this.stride)) continue;
            }
            if (!best || t.c >= best.c) best = t;
        }
        return best;
    }

    moved() {
        const c = this.info.Chapters[this.c], left = this.scrolls ? 0 : this.pages - 1 - this.page;
        const mins = w => { const m = Math.round(w / this.set.wpm); return m < 1 ? 'under 1 min' : m < 60 ? m + ' min' : Math.floor(m / 60) + ' h ' + (m % 60 ? m % 60 + ' min' : ''); };
        const t = this.entry(), p = this.percent();
        this.r.place({
            percent: p, chapter: this.c, offset: this.page || this.win.scrollY > 10 ? this.offset() : 0,
            name: t ? t.Title : `Part ${this.c + 1} of ${this.info.Chapters.length}`,
            left: this.scrolls ? '' : left ? `${left} page${left > 1 ? 's' : ''} left in chapter` : 'Last page of chapter',
            time: p >= 1 ? '' : mins(this.total - this.before[this.c] - c.Words * this.frac()) + ' left in book'
        });
    }

    contents() { const now = this.entry(); return this.toc.map(t => ({ name: t.Title, depth: t.Depth, now: t === now, go: () => this.show(t.c, t.Href.includes('#') ? { id: t.Href.split('#')[1] } : {}) })); }

    // ---- Highlights and search ----
    paint(found) {
        const C = this.win && this.win.CSS && this.win.CSS.highlights;
        if (!C) return;
        for (const k of Object.keys(COLOURS)) {
            const rs = this.r.marks.filter(m => m.Type === 'highlight' && m.Chapter === this.c && m.Colour === k).map(m => this.range(m.Start, m.End)).filter(Boolean);
            C.set('rd-' + k, new this.win.Highlight(...rs));
        }
        const f = found && this.range(found[0], found[1]);
        C.set('rd-found', f ? new this.win.Highlight(f) : new this.win.Highlight());
    }

    marked() {
        const a = this.offset();
        if (this.scrolls) return this.r.marks.find(m => m.Type === 'bookmark' && m.Chapter === this.c && Math.abs(m.Start - a) < 400);
        return this.r.marks.find(m => m.Type === 'bookmark' && m.Chapter === this.c && this.spot(m.Start) === this.page);
    }

    bookmark() {
        const o = this.offset(), r = this.range(o, Math.min(this.length, o + 90)), t = this.entry();
        return { Type: 'bookmark', Chapter: this.c, Start: o, End: o, Text: (r ? r.toString() : '').replace(/\s+/g, ' ').trim() || (t && t.Title) || 'Picture', Note: t && t.Title };
    }

    goMark(m) { return this.show(m.Chapter, { o: m.Start }); }

    async search(q, out, still) {
        q = q.toLowerCase(); let n = 0;
        for (let c = 0; c < this.info.Chapters.length && n < 300; c++) {
            if (!still()) return;
            let text;
            try {
                const res = await fetch(this.src(this.info.Chapters[c].Href));
                const doc = new DOMParser().parseFromString(await res.text(), /xhtml/.test(res.headers.get('content-type')) ? 'application/xhtml+xml' : 'text/html');
                const w = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT); text = '';
                while (w.nextNode()) if (!/^(style|script)$/i.test(w.currentNode.parentNode.localName)) text += w.currentNode.data;
            } catch (_) { continue; }
            if (!still()) return;
            // Line breaks count as spaces, so phrases are found across them.
            const low = text.toLowerCase().replace(/\s/g, ' ');
            if (low.length !== text.length) continue;
            const t = this.toc.filter(x => x.c <= c).pop();
            for (let i = low.indexOf(q); i >= 0 && n < 300; i = low.indexOf(q, i + q.length), n++) {
                const at = i;
                out({ where: t ? t.Title : 'Part ' + (c + 1), before: text.slice(Math.max(0, at - 50), at), hit: text.slice(at, at + q.length), after: text.slice(at + q.length, at + q.length + 70), go: async () => { await this.show(c, { o: at }); this.paint([at, at + q.length]); } });
            }
        }
    }

    // ---- Touch, mouse and keys inside the frame ----
    listen(doc) {
        const r = this.r; let down = null, wheel = 0;
        doc.addEventListener('keydown', e => r.key(e));
        doc.addEventListener('click', e => {
            const a = e.target.closest && e.target.closest('a,area');
            if (a && (a.getAttribute('href') || a.getAttribute('xlink:href'))) {
                e.preventDefault();
                if (typeof a.href !== 'string') return;
                const u = new URL(a.href, doc.baseURI), base = new URL(this.src('x')).pathname.slice(0, -1);
                if (u.origin === location.origin && u.pathname.startsWith(base)) {
                    const c = this.chapterOf(decodeURIComponent(u.pathname.slice(base.length)));
                    if (c >= 0) { r.remember(); this.show(c, u.hash ? { id: decodeURIComponent(u.hash.slice(1)) } : {}); }
                } else if (/^https?:$/.test(u.protocol) && confirm('Open this link from the book?\n\n' + u.href)) window.open(u.href, '_blank', 'noopener,noreferrer');
                return;
            }
            if (!doc.getSelection().isCollapsed) return;
            if (r.pop) return r.popup(null);
            const m = this.hitMark(e);
            if (m) return r.popup(r.markMenu(m), e.clientX, e.clientY);
            if (this.scrolls) return r.toggle();
            r.tap(e.clientX / this.frame.clientWidth);
        });
        const picked = () => setTimeout(() => {
            const s = doc.getSelection();
            if (!s.rangeCount || s.isCollapsed || !s.toString().trim()) return;
            const g = s.getRangeAt(0), b = g.getBoundingClientRect(), a = this.offsetOf(g.startContainer, g.startOffset), z = this.offsetOf(g.endContainer, g.endOffset);
            if (z > a) r.popup(r.pickMenu({ Type: 'highlight', Chapter: this.c, Start: a, End: z, Text: s.toString().replace(/\s+/g, ' ').trim().slice(0, 1500) }, () => doc.getSelection().removeAllRanges()), b.left + b.width / 2, b.top);
        }, 10);
        doc.addEventListener('mouseup', picked);
        doc.addEventListener('touchstart', e => { down = e.touches.length === 1 ? { x: e.touches[0].clientX, y: e.touches[0].clientY, t: Date.now() } : null; }, { passive: true });
        doc.addEventListener('touchend', e => {
            if (!doc.getSelection().isCollapsed) { down = null; return picked(); }
            if (!down || this.scrolls) return;
            const x = e.changedTouches[0].clientX - down.x, y = e.changedTouches[0].clientY - down.y, quick = Date.now() - down.t < 700; down = null;
            if (quick && Math.abs(x) > 45 && Math.abs(x) > Math.abs(y) * 1.5) r.step((x < 0 ? 1 : -1) * (this.rtl ? -1 : 1));
        }, { passive: true });
        doc.addEventListener('wheel', e => {
            if (this.scrolls || e.ctrlKey) return;
            e.preventDefault();
            const now = Date.now(); if (now - wheel < 260 || Math.abs(e.deltaY) + Math.abs(e.deltaX) < 8) return;
            wheel = now; r.step(e.deltaY + e.deltaX > 0 ? 1 : -1);
        }, { passive: false });
        let wait1 = 0;
        doc.addEventListener('scroll', () => {
            // Focus and find-in-page can push the frame sideways; pages are moved with a transform only.
            if (!this.scrolls) { doc.documentElement.scrollLeft = 0; doc.body.scrollLeft = 0; return; }
            clearTimeout(wait1); wait1 = setTimeout(() => { if (this.doc === doc) this.moved(); }, 120);
        });
        if (this.scrolls) return this.ends(doc);
    }

    /** Scrolling stops at the end of a chapter, so offer the next one there. */
    ends(doc) {
        const more = this.c + 1 < this.info.Chapters.length || true;
        if (!more || doc.querySelector('.rd-next')) return;
        const b = doc.createElementNS('http://www.w3.org/1999/xhtml', 'button');
        b.className = 'rd-next'; b.textContent = this.c + 1 < this.info.Chapters.length ? 'Next chapter' : 'Finish book';
        b.style.cssText = 'display:block;margin:3em auto 0;padding:.7em 1.6em;font:inherit;border:1px solid currentColor;border-radius:.6em;background:none;cursor:pointer';
        b.addEventListener('click', e => { e.stopPropagation(); this.chapter(1); });
        doc.body.append(b);
    }

    hitMark(e) {
        const p = this.doc.caretPositionFromPoint ? this.doc.caretPositionFromPoint(e.clientX, e.clientY) : null, q = !p && this.doc.caretRangeFromPoint ? this.doc.caretRangeFromPoint(e.clientX, e.clientY) : null;
        const n = p ? p.offsetNode : q && q.startContainer;
        if (!n || n.nodeType !== 3) return null;
        const o = this.offsetOf(n, p ? p.offset : q.startOffset), m = this.r.marks.find(x => x.Type === 'highlight' && x.Chapter === this.c && o >= x.Start && o <= x.End);
        // The nearest character can be far from an empty margin.
        return m && [...this.range(m.Start, m.End).getClientRects()].some(b => e.clientX >= b.left - 2 && e.clientX <= b.right + 2 && e.clientY >= b.top - 2 && e.clientY <= b.bottom + 2) ? m : null;
    }

    refresh(what) {
        if (!this.doc) return;
        // The place last shown. Measuring now would mix the old layout with the new settings.
        const o = this.r.at ? this.r.at.offset : 0;
        if (what === 'flow') { const c = this.c; this.c = -1; this.doc = null; this.page = 0; return this.show(c, { o }); }
        this.layout(); this.place({ o }); this.paint(); this.moved();
    }
}

// ---- Comics and PDFs: whole pages, singly, in pairs, or as one long strip ----
class PageView {
    constructor(r, source) { this.r = r; this.source = source; this.p = 0; this.turn = 0; this.ratios = []; }

    get set() { return this.r.set; }
    get rtl() { return this.r.rtl; }

    async start() {
        this.n = await this.source.open();
        this.p = clamp(this.r.info.State.Chapter, 0, this.n - 1);
        return this.build();
    }

    stop() { this.turn++; if (this.eye) this.eye.disconnect(); this.source.close(); this.r.stage.replaceChildren(); }

    async build() {
        this.turn++; if (this.eye) this.eye.disconnect();
        this.r.root.classList.toggle('scrolls', this.set.view === 'strip');
        this.r.stage.classList.toggle('rd-inv', this.set.invert && this.r.info.Kind === 'pdf');
        return this.set.view === 'strip' ? this.strip() : this.pair();
    }

    /** Wide pictures are already two pages, and covers stand alone. */
    async pairAt(p) {
        if (this.set.view !== 'double' || p === 0 || p + 1 >= this.n) return 1;
        const [a, b] = await Promise.all([this.ratio(p), this.ratio(p + 1)]);
        return a < 1 && b < 1 ? 2 : 1;
    }

    async ratio(p) { return this.ratios[p] || (this.ratios[p] = await this.source.ratio(p)); }

    async pair() {
        const mine = ++this.turn, spin = setTimeout(() => this.r.busy(true), 300);
        try {
            const count = await this.pairAt(this.p), list = count === 2 ? [this.p, this.p + 1] : [this.p];
            const ratios = await Promise.all(list.map(p => this.ratio(p)));
            const W = this.r.stage.clientWidth, H = this.r.stage.clientHeight, sum = ratios.reduce((a, b) => a + b, 0);
            const fit = Math.min(H, W / sum), high = (this.set.zoom === 0 ? W / sum : fit * this.set.zoom);
            const els = await Promise.all(list.map((p, i) => this.source.page(p, high * ratios[i], high)));
            if (mine !== this.turn) return;
            els.forEach((e, i) => { e.style.width = high * ratios[i] + 'px'; e.style.height = high + 'px'; });
            const spread = h('div', { class: 'spread' }, this.rtl ? els.reverse() : els), box = h('div', { class: 'rd-pages', tabindex: '-1' }, spread);
            this.listen(box);
            this.r.stage.replaceChildren(box);
            box.scrollLeft = this.rtl ? box.scrollWidth : 0;
            this.count = count; this.box = box;
            this.moved();
            for (const n of [1, 2, 3, -1]) { const p = this.p + count - 1 + n; if (p >= 0 && p < this.n) this.source.warm(p); }
        } catch (_) { if (mine === this.turn) this.r.fail('This page couldn’t be loaded. Check the connection to Jellyfin.', () => this.pair()); }
        finally { clearTimeout(spin); if (mine === this.turn) this.r.busy(false); }
    }

    async strip() {
        const mine = this.turn, W = this.r.stage.clientWidth, width = Math.round(Math.min(W, 820) * (this.set.zoom || W / Math.min(W, 820))), guess = await this.ratio(Math.min(this.p, this.n - 1)).catch(() => .7);
        if (mine !== this.turn) return;
        const cells = Array.from({ length: this.n }, (_, i) => { const c = h('div', { 'data-p': i }); c.style.width = width + 'px'; c.style.height = width / (this.ratios[i] || guess) + 'px'; return c; });
        const box = h('div', { class: 'rd-strip', tabindex: '-1' }, cells);
        this.r.stage.replaceChildren(box); this.box = box; this.listen(box);
        const fill = async c => {
            if (c.firstChild || c.dataset.on) return; c.dataset.on = 1;
            try {
                const p = +c.dataset.p, r = await this.ratio(p), e = await this.source.page(p, width, width / r);
                if (mine !== this.turn) return;
                // Keep the page being read still when one above it turns out taller.
                const old = c.offsetHeight, high = width / r, above = c.offsetTop + old <= box.scrollTop;
                c.style.height = high + 'px'; if (above) box.scrollTop += high - old;
                c.replaceChildren(e);
            } catch (_) { delete c.dataset.on; }
        };
        this.eye = new IntersectionObserver(l => l.forEach(x => { if (x.isIntersecting) fill(x.target); else if (Math.abs(+x.target.dataset.p - this.p) > 8) { x.target.replaceChildren(); delete x.target.dataset.on; } }), { root: box, rootMargin: '200% 0px' });
        cells.forEach(c => this.eye.observe(c));
        this.cells = cells;
        box.scrollTop = cells[this.p].offsetTop;
        box.addEventListener('scroll', () => {
            const mid = box.scrollTop + box.clientHeight / 2; let p = this.p;
            while (p + 1 < this.n && cells[p + 1].offsetTop <= mid) p++;
            while (p > 0 && cells[p].offsetTop > mid) p--;
            if (box.scrollTop + box.clientHeight >= box.scrollHeight - 2) p = this.n - 1;
            if (p !== this.p) { this.p = p; this.moved(); }
        }, { passive: true });
        this.count = 1; this.moved(); this.r.busy(false);
    }

    async move(d) {
        this.r.popup(null);
        if (this.set.view === 'strip') {
            if (d > 0 && this.box.scrollTop + this.box.clientHeight >= this.box.scrollHeight - 2) return this.r.finished();
            return this.box.scrollBy({ top: d * this.box.clientHeight * .85, behavior: this.set.animate && !calm() ? 'smooth' : 'auto' });
        }
        if (d > 0) { if (this.p + this.count >= this.n) return this.r.finished(); this.p += this.count; return this.pair(); }
        if (this.p === 0) return;
        const back = this.p >= 3 && await this.pairAt(this.p - 2) === 2 ? 2 : 1;
        this.p -= back; return this.pair();
    }

    go(p) { this.p = clamp(p, 0, this.n - 1); if (this.set.view === 'strip') { this.box.scrollTop = this.cells[this.p].offsetTop; return this.moved(); } return this.pair(); }
    toPercent(f) { return this.go(Math.round(f * (this.n - 1))); }
    percent() { return this.p + (this.count || 1) >= this.n ? 1 : this.p / Math.max(1, this.n - 1); }
    atEnd() { return this.p + (this.count || 1) >= this.n; }

    moved() {
        const a = this.p + 1, b = this.p + (this.count || 1), t = this.contents().filter(x => x.p <= this.p).pop();
        this.r.place({ percent: this.percent(), chapter: this.p, offset: 0, name: t ? t.name : `Page ${a}${b > a ? '–' + b : ''} of ${this.n}`, left: t ? `Page ${a}${b > a ? '–' + b : ''} of ${this.n}` : '', time: '' });
    }

    contents() { return (this.source.outline || []).map(t => ({ ...t, go: () => this.go(t.p) })); }
    marked() { return this.r.marks.find(m => m.Type === 'bookmark' && m.Chapter >= this.p && m.Chapter < this.p + (this.count || 1)); }
    bookmark() { return { Type: 'bookmark', Chapter: this.p, Start: 0, End: 0, Text: 'Page ' + (this.p + 1) }; }
    goMark(m) { return this.go(m.Chapter); }

    async search(q, out, still) {
        q = q.toLowerCase(); let n = 0;
        for (let p = 0; p < this.n && n < 300 && still(); p++) {
            const text = await this.source.text(p).catch(() => ''), low = text.toLowerCase();
            for (let i = low.indexOf(q); i >= 0 && n < 300 && still(); i = low.indexOf(q, i + q.length), n++) out({ where: 'Page ' + (p + 1), before: text.slice(Math.max(0, i - 50), i), hit: text.slice(i, i + q.length), after: text.slice(i + q.length, i + q.length + 70), go: () => this.go(p) });
        }
    }

    listen(box) {
        let down = null, drag = false, last = 0, tapped = 0; const r = this.r, strip = this.set.view === 'strip', big = () => box.scrollWidth > box.clientWidth + 4;
        box.addEventListener('click', e => {
            if (drag) { drag = false; return; }
            // A double tap zooms, so wait a moment before treating the first tap as a page turn in the middle.
            const x = e.clientX / box.clientWidth, mid = x > .3 && x < .7;
            if (strip || !mid) return strip ? r.toggle() : r.tap(x);
            if (tapped) { clearTimeout(tapped); tapped = 0; return r.change('zoom', this.set.zoom > 1 ? 1 : 2); }
            tapped = setTimeout(() => { tapped = 0; r.toggle(); }, 230);
        });
        box.addEventListener('touchstart', e => { down = e.touches.length === 1 ? { x: e.touches[0].clientX, y: e.touches[0].clientY, t: Date.now() } : null; }, { passive: true });
        box.addEventListener('touchend', e => {
            if (!down || strip || big()) return;
            const x = e.changedTouches[0].clientX - down.x, y = e.changedTouches[0].clientY - down.y; down = null;
            if (Math.abs(x) > 45 && Math.abs(x) > Math.abs(y) * 1.5) r.step((x < 0 ? 1 : -1) * (this.rtl ? -1 : 1));
        }, { passive: true });
        // Drag a zoomed page around with the mouse.
        box.addEventListener('mousedown', e => {
            if (e.button || strip) return; e.preventDefault();
            const from = { x: e.clientX, y: e.clientY, l: box.scrollLeft, t: box.scrollTop }; drag = false;
            const mv = m => { if (Math.abs(m.clientX - from.x) + Math.abs(m.clientY - from.y) > 6) drag = true; if (drag) { box.scrollLeft = from.l - m.clientX + from.x; box.scrollTop = from.t - m.clientY + from.y; } };
            const up = () => { removeEventListener('mousemove', mv); removeEventListener('mouseup', up); };
            addEventListener('mousemove', mv); addEventListener('mouseup', up);
        });
        box.addEventListener('wheel', e => {
            if (e.ctrlKey) { e.preventDefault(); return r.change('zoom', clamp(Math.round(((this.set.zoom || 1) + (e.deltaY < 0 ? .25 : -.25)) * 4) / 4, .5, 4)); }
            if (strip) return;
            const end = e.deltaY > 0 ? box.scrollTop + box.clientHeight >= box.scrollHeight - 2 : box.scrollTop <= 1;
            if (!end) return;
            e.preventDefault();
            const now = Date.now(); if (now - last < 300 || Math.abs(e.deltaY) < 8) return;
            last = now; r.step(e.deltaY > 0 ? 1 : -1);
        }, { passive: false });
    }

    refresh() { return this.build(); }
}

/** Pictures straight out of the comic file. */
class ComicSource {
    constructor(info) { this.info = info; this.kept = new Map(); }
    async open() { return this.info.Pages.length; }
    close() { this.kept.clear(); }
    src(p) { return url('File/' + this.info.Ticket + '/' + this.info.Pages[p].split('/').map(encodeURIComponent).join('/')); }
    load(p) {
        if (!this.kept.has(p)) {
            const i = new Image(); i.alt = 'Page ' + (p + 1); i.draggable = false; i.src = this.src(p);
            const ok = i.decode().then(() => i); ok.catch(() => this.kept.delete(p));
            this.kept.set(p, ok);
            if (this.kept.size > 14) this.kept.delete(this.kept.keys().next().value);
        }
        return this.kept.get(p);
    }
    warm(p) { this.load(p).catch(() => {}); }
    async ratio(p) { const i = await this.load(p); return i.naturalWidth / i.naturalHeight; }
    async page(p) { const i = await this.load(p); return i.isConnected ? i.cloneNode() : i; }
    async text() { return ''; }
}

/** Uses the PDF engine that already comes with Jellyfin's web page. */
class PdfSource {
    constructor(info) { this.info = info; }

    static engine() {
        return PdfSource.lib || (PdfSource.lib = (async () => {
            const res = await fetch(url('pdf.js'));
            if (!res.ok) throw new Error();
            // The file adds itself to a list named webpackChunk. Give it a list of our own and start what lands there.
            const list = [], self2 = new Proxy({ webpackChunk: list }, { get: (o, k) => k in o ? o[k] : typeof window[k] === 'function' && !/^[A-Z]/.test(String(k)) ? window[k].bind(window) : window[k], has: () => true });
            new Function('self', await res.text())(self2);
            const mods = Object.assign({}, ...list.map(x => x[1])), made = {};
            const need = id => {
                if (made[id]) return made[id].exports;
                const m = made[id] = { exports: {}, id, loaded: false };
                if (!mods[id]) return m.exports;
                mods[id].call(m.exports, m, m.exports, need); m.loaded = true;
                return m.exports;
            };
            Object.assign(need, {
                m: mods, o: (o, k) => Object.prototype.hasOwnProperty.call(o, k), g: window, amdO: {}, amdD: () => { throw new Error(); },
                d: (e, d) => { for (const k in d) if (!need.o(e, k)) Object.defineProperty(e, k, { enumerable: true, get: d[k] }); },
                r: e => Object.defineProperty(e, '__esModule', { value: true }), n: m => { const f = m && m.__esModule ? () => m.default : () => m; need.d(f, { a: f }); return f; },
                nmd: m => { m.paths = []; m.children = m.children || []; return m; }, hmd: m => m, e: () => Promise.reject(new Error()), p: ApiClient.getUrl('web/'), u: () => ''
            });
            for (const id of Object.keys(mods)) { let x; try { x = need(id); } catch (_) { continue; } const lib = x && x.getDocument ? x : x && x.default && x.default.getDocument ? x.default : null; if (lib) { lib.GlobalWorkerOptions.workerSrc = ApiClient.getUrl('web/libraries/pdf.worker.js'); return lib; } }
            throw new Error();
        })().catch(e => { PdfSource.lib = null; throw e; }));
    }

    async open() {
        const lib = await PdfSource.engine();
        this.task = lib.getDocument({ url: url('File/' + this.info.Ticket + '/book.pdf'), disableAutoFetch: true, isEvalSupported: false });
        this.doc = await this.task.promise;
        this.outline = [];
        this.reading = this.chapters().catch(() => {});
        return this.doc.numPages;
    }

    async chapters() {
        const walk = async (l, depth) => {
            for (const t of l) {
                if (this.outline.length > 400) return;
                try { const d = typeof t.dest === 'string' ? await this.doc.getDestination(t.dest) : t.dest; if (d) this.outline.push({ name: t.title.trim(), depth, p: typeof d[0] === 'object' ? await this.doc.getPageIndex(d[0]) : d[0] }); } catch (_) { /* a broken link in the file */ }
                if (t.items && t.items.length && depth < 3) await walk(t.items, depth + 1);
            }
        };
        const o = await this.doc.getOutline(); if (o) await walk(o, 0);
    }

    close() { if (this.task) this.task.destroy(); }
    warm(p) { this.doc.getPage(p + 1).catch(() => {}); }
    async ratio(p) { const v = (await this.doc.getPage(p + 1)).getViewport({ scale: 1 }); return v.width / v.height; }

    async page(p, width) {
        const page = await this.doc.getPage(p + 1), base = page.getViewport({ scale: 1 }), sharp = Math.min(window.devicePixelRatio || 1, 2.5);
        // Very large canvases fail on phones and tablets.
        const scale = Math.min(width * sharp / base.width, Math.sqrt(16e6 / (base.width * base.height))), v = page.getViewport({ scale });
        const c = h('canvas', { role: 'img', 'aria-label': 'Page ' + (p + 1) }); c.width = Math.round(v.width); c.height = Math.round(v.height);
        await page.render({ canvasContext: c.getContext('2d'), viewport: v }).promise;
        return c;
    }

    async text(p) { return (await (await this.doc.getPage(p + 1)).getTextContent()).items.map(i => i.str + (i.hasEOL ? ' ' : '')).join(''); }
}

// ---- The window around them ----
class Reader {
    constructor(id, again) {
        this.id = id; this.again = again; this.pop = null; this.side = null; this.marks = []; this.at = null; this.since = Date.now();
        try { this.set = { ...DEFAULTS, ...JSON.parse(localStorage.getItem('booksPlugin.settings') || '{}') }; } catch (_) { this.set = { ...DEFAULTS }; }
        for (const [k, l] of [['theme', THEMES], ['font', FONTS]]) if (!l[this.set[k]]) this.set[k] = DEFAULTS[k];
        this.build();
    }

    build() {
        const b = (ic, label, on, more) => h('button', { type: 'button', class: 'ic ' + ((more && more.class) || ''), title: label, 'aria-label': label, onclick: on }, icon(ic));
        this.name = h('div', { class: 'rd-name' }, h('b'), h('span'));
        this.bMark = b('bookmark_border', 'Bookmark this page (B)', () => this.bookmark());
        this.bFind = b('search', 'Search in this book (/)', () => this.panel('find'));
        this.bFull = b('fullscreen', 'Full screen (F)', () => this.full(), { class: document.documentElement.requestFullscreen ? 'rd-hide' : 'rd-hide hide' });
        this.bar = h('div', { class: 'rd-bar rd-top' }, b('arrow_back', 'Close book (Esc)', () => this.close()), b('toc', 'Contents, bookmarks and highlights (T)', () => this.panel('toc')), this.name, this.bFind, this.bMark, b('text_fields', 'Reading settings (S)', () => this.panel('settings')), this.bFull);
        this.slide = h('input', { type: 'range', min: 0, max: 1000, step: 1, 'aria-label': 'Place in the book', oninput: () => { this.sliding = true; this.fPct.textContent = Math.round(this.slide.value / 10) + '%'; }, onchange: async () => { const f = this.slide.value / 1000; this.remember(); this.sliding = false; await this.view.toPercent(this.mirror() ? 1 - f : f); } });
        this.fName = h('span'); this.fTime = h('span', { class: 'rd-hide' }); this.fPct = h('span');
        this.bBack = h('button', { type: 'button', hidden: true, style: 'text-decoration:underline', onclick: () => this.back() }, 'Go back');
        this.foot = h('div', { class: 'rd-bar rd-bot' }, this.slide, h('div', { class: 'rd-facts' }, this.fName, this.bBack, this.fTime, this.fPct));
        this.stage = h('div', { class: 'rd-stage' });
        this.low = h('div', { class: 'rd-foot', 'aria-hidden': 'true' }, h('span'), h('span'));
        this.live = h('div', { role: 'status' });
        this.root = h('div', { class: 'rd', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Book reader', tabindex: '-1' }, h('style', null, CSS_TEXT), this.stage, this.low, this.bar, this.foot, this.live);
        this.theme();
    }

    theme() { const t = THEMES[this.set.theme]; for (const k of ['bg', 'fg', 'ui']) this.root.style.setProperty('--' + k, t[k]); this.root.style.colorScheme = this.set.theme === 'light' || this.set.theme === 'sepia' ? 'light' : 'dark'; }

    async open() {
        this.from = document.activeElement;
        document.body.append(this.root); document.documentElement.style.overflow = 'hidden';
        history.pushState({ ...history.state, bookReader: true }, '');
        this.hash = location.hash;
        this.onpop = e => { if (!(e.state && e.state.bookReader)) this.close(true); };
        this.onkey = e => { if (this.root.contains(e.target) || e.target === document.body) this.key(e); };
        this.onhide = () => { if (document.hidden) this.save(true); else this.awake(); };
        let sized = 0; this.onsize = () => { clearTimeout(sized); sized = setTimeout(() => { if (this.view) this.view.refresh(); }, 180); };
        addEventListener('popstate', this.onpop); document.addEventListener('keydown', this.onkey, true); document.addEventListener('visibilitychange', this.onhide); addEventListener('pagehide', this.onhide);
        this.sizes = new ResizeObserver(() => { const w = this.stage.clientWidth + 'x' + this.stage.clientHeight; if (this.was && this.was !== w) this.onsize(); this.was = w; }); this.sizes.observe(this.stage);
        this.root.focus(); this.busy(true); this.awake();
        try {
            this.info = await ApiClient.getJSON(url('Open/' + this.id));
        } catch (e) {
            let m = 'This book couldn’t be opened. Check the connection to Jellyfin.';
            try { m = (await e.json()).Message || m; } catch (_) { /* no details sent */ }
            this.busy(false); return this.fail(m, null);
        }
        if (this.closed) return;
        const i = this.info; this.marks = i.State.Marks || [];
        if (this.again) Object.assign(i.State, { Chapter: 0, Offset: 0, Percent: 0 });
        this.name.children[0].textContent = i.Title; this.name.children[1].textContent = i.Author || i.Series || '';
        this.group = 'booksPlugin.series.' + (i.Series || this.id);
        let own = {}; try { own = JSON.parse(localStorage.getItem(this.group) || '{}'); } catch (_) { /* start fresh */ }
        this.rtl = own.rtl === undefined ? i.Rtl : own.rtl;
        if (i.Kind !== 'epub') this.set.view = own.view || (i.Kind === 'comic' && innerWidth > innerHeight * 1.15 ? 'double' : this.set.view === 'strip' ? 'single' : this.set.view);
        this.set.zoom = 1;
        if (i.Kind === 'comic') this.bFind.hidden = true, this.bFind.style.display = 'none';
        if (i.Kind === 'other') { this.busy(false); return this.fail('This kind of file can’t be read in the browser. You can download it and open it on an e-reader.', null, true); }
        this.view = i.Kind === 'epub' ? new BookView(this) : new PageView(this, i.Kind === 'comic' ? new ComicSource(i) : new PdfSource(i));
        try { await this.view.start(); } catch (_) { if (!this.closed) { this.busy(false); return this.fail('This book couldn’t be opened. The file may be damaged.', null, true); } }
        // Show the controls for a moment, so people know they are there.
        this.hint = setTimeout(() => { if (!this.side && !this.pop && !this.bar.matches(':hover,:focus-within') && !this.foot.matches(':hover')) this.root.classList.add('bare'); }, 2600);
    }

    async awake() { try { if (navigator.wakeLock && !document.hidden && !this.closed) this.lock = await navigator.wakeLock.request('screen'); } catch (_) { /* not allowed here */ } }

    close(fromHistory) {
        if (this.closed) return; this.closed = true;
        this.save(true); clearTimeout(this.hint); clearTimeout(this.saving);
        removeEventListener('popstate', this.onpop); document.removeEventListener('keydown', this.onkey, true); document.removeEventListener('visibilitychange', this.onhide); removeEventListener('pagehide', this.onhide);
        this.sizes.disconnect(); if (this.lock) this.lock.release().catch(() => {});
        if (this.view) this.view.stop();
        if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
        this.root.remove(); document.documentElement.style.overflow = '';
        if (!fromHistory && history.state && history.state.bookReader) history.back();
        if (this.from && this.from.isConnected) this.from.focus({ preventScroll: true });
        dispatchEvent(new CustomEvent('books-closed', { detail: { id: this.id, next: this.goNext } }));
    }

    // ---- Moving ----
    mirror() { return this.info.Kind !== 'epub' && this.rtl && this.set.view !== 'strip'; }
    step(d) { if (!this.view || this.msg) return; this.view.move(d); }
    toggle() { clearTimeout(this.hint); if (this.side) return this.panel(null); this.root.classList.toggle('bare'); }
    /** A tap at the left or right edge turns the page, the middle shows the controls. */
    tap(x) {
        if (this.side) return this.panel(null);
        const turned = x < .3 ? -1 : x > .7 ? 1 : 0;
        if (!turned) return this.toggle();
        this.step(turned * (this.view.rtl ? -1 : 1));
    }

    full() { if (document.fullscreenElement) document.exitFullscreen(); else document.documentElement.requestFullscreen().catch(() => {}); }

    key(e) {
        if (this.closed) return;
        e.stopPropagation();
        const typing = /^(input|textarea|select)$/i.test(e.target.localName) && e.target.type !== 'range';
        if (e.key === 'Tab') return this.tab(e);
        if (e.key === 'Escape') { e.preventDefault(); if (this.pop) return this.popup(null); if (this.side) return this.panel(null); if (document.fullscreenElement) return document.exitFullscreen(); return this.close(); }
        if (typing || e.ctrlKey || e.metaKey || e.altKey || !this.view) return;
        const onButton = /^(button|input)$/i.test(e.target.localName) && !(this.view.doc && e.target.ownerDocument === this.view.doc);
        const side = this.view.rtl ? -1 : 1, k = e.key.length === 1 ? e.key.toLowerCase() : e.key;
        const acts = {
            ArrowRight: () => this.step(side), ArrowLeft: () => this.step(-side), PageDown: () => this.step(1), PageUp: () => this.step(-1), ' ': () => this.step(e.shiftKey ? -1 : 1),
            Home: () => { this.remember(); this.view.toPercent(0); }, End: () => { this.remember(); this.view.toPercent(1); },
            f: () => this.full(), b: () => this.bookmark(), t: () => this.panel('toc'), s: () => this.panel('settings'), '/': () => this.info.Kind !== 'comic' && this.panel('find'), m: () => this.toggle(),
            '+': () => this.bigger(1), '=': () => this.bigger(1), '-': () => this.bigger(-1)
        };
        if (!acts[k] || (onButton && (k === ' ' || (e.target.type === 'range' && /^(Arrow|Home|End|Page)/.test(k))))) return;
        if (this.side && /^(Arrow|Page|Home|End| )/.test(k)) return;
        e.preventDefault(); acts[k]();
    }

    tab(e) {
        // Keep the Tab key inside the reader.
        if (this.root.classList.contains('bare')) this.root.classList.remove('bare');
        const all = [...(this.side || this.pop || this.root).querySelectorAll('button:not(:disabled),input,select')].filter(x => x.offsetParent !== null), first = all[0], last = all[all.length - 1];
        if (!first) return;
        const now = document.activeElement;
        if (!all.includes(now) || (e.shiftKey ? now === first : now === last)) { e.preventDefault(); (e.shiftKey ? last : first).focus(); }
    }

    bigger(d) { if (this.info.Kind === 'epub') this.change('size', clamp(this.set.size + d, 12, 44)); else this.change('zoom', clamp((this.set.zoom || 1) + d * .25, .5, 4)); }

    /** Learns how fast this person reads from how long pages stay open. */
    pace(words) {
        const t = (Date.now() - this.since) / 60000; this.since = Date.now();
        if (!words || words < 60 || t < .08 || t > 6) return;
        const w = words / t; if (w < 60 || w > 900) return;
        this.set.wpm = Math.round(this.set.wpm * .9 + w * .1); this.keep();
    }

    remember() { if (!this.at) return; this.old = { Chapter: this.at.chapter, Start: this.at.offset }; this.bBack.hidden = false; }
    back() { const o = this.old; this.old = null; this.bBack.hidden = true; if (o) this.view.goMark(o); }

    place(p) {
        this.at = p;
        if (this.msg) { this.msg.remove(); this.msg = null; }
        const pct = p.percent >= 1 ? 100 : Math.min(99, Math.floor(p.percent * 100));
        if (!this.sliding) { this.slide.value = Math.round((this.mirror() ? 1 - p.percent : p.percent) * 1000); this.slide.setAttribute('aria-valuetext', pct + '%'); this.fPct.textContent = pct + '%'; }
        this.fName.textContent = [p.name, p.left].filter(Boolean).join(' · '); this.fTime.textContent = p.time;
        this.low.children[0].textContent = this.info.Kind === 'epub' ? p.left : ''; this.low.children[1].textContent = this.info.Kind === 'epub' ? pct + '%' : '';
        this.flag();
        clearTimeout(this.saving); this.saving = setTimeout(() => this.save(), 1500);
    }

    flag() {
        const on = !!this.view.marked();
        this.bMark.firstChild.className = 'material-icons ' + (on ? 'bookmark' : 'bookmark_border'); this.bMark.setAttribute('aria-pressed', String(on));
        if (this.ribbon) this.ribbon.remove(); this.ribbon = on ? h('div', { class: 'rd-mark' }, icon('bookmark')) : null; if (on) this.stage.after(this.ribbon);
    }

    save(now) {
        if (!this.at || !this.info || (now && !this.dirty && this.sent === JSON.stringify(this.at))) return;
        const done = this.at.percent >= .985 || !!this.done, body = { Chapter: this.at.chapter, Offset: this.at.offset, Percent: this.at.percent, Finished: done, Marks: this.marks };
        this.sent = JSON.stringify(this.at); this.dirty = false;
        // Jellyfin's own helper can't finish a request after the page has gone.
        const data = JSON.stringify(body);
        fetch(url('State/' + this.id), { method: 'POST', keepalive: data.length < 60000, headers: { 'Content-Type': 'application/json', Authorization: `MediaBrowser Token="${ApiClient.accessToken()}"` }, body: data })
            .then(r => { if (!r.ok) throw new Error(); this.warned = false; }).catch(() => { this.dirty = true; if (!this.closed && !this.warned) { this.warned = true; this.toast('Your place couldn’t be saved. Trying again on the next page.'); } });
    }

    finished() {
        this.done = true; this.at.percent = 1; this.dirty = true; this.save(true);
        const n = this.info.Next;
        this.show(h('div', { class: 'rd-msg', style: 'background:var(--bg)' }, h('h2', null, 'Finished'), h('p', null, this.info.Title), h('div', { class: 'rd-acts' },
            n && h('button', { type: 'button', class: 'rd-go', onclick: () => { this.goNext = n.Id; this.close(); } }, 'Read next: ' + n.Name), h('button', { type: 'button', class: n ? 'rd-alt' : 'rd-go', onclick: () => this.close() }, 'Close book'),
            h('button', { type: 'button', class: 'rd-alt', onclick: () => { this.msg.remove(); this.msg = null; this.root.focus(); } }, 'Stay on the last page'))));
    }

    // ---- Messages ----
    busy(on) { if (on === !!this.spin) return; if (this.spin) this.spin.remove(); this.spin = on ? h('div', { class: 'rd-wait', role: 'status', 'aria-label': 'Loading' }) : null; if (on) this.stage.after(this.spin); }
    show(el) { if (this.msg) this.msg.remove(); this.msg = el; this.stage.after(el); const b = el.querySelector('button'); if (b) b.focus(); }
    fail(text, again, get) {
        this.root.classList.remove('bare');
        this.show(h('div', { class: 'rd-msg', role: 'alert' }, h('p', null, text), h('div', { class: 'rd-acts' }, again && h('button', { type: 'button', class: 'rd-go', onclick: () => { this.msg.remove(); this.msg = null; again(); } }, 'Try again'),
            get && h('a', { class: 'rd-go', style: 'border-radius:.5em;text-decoration:none', href: ApiClient.getItemDownloadUrl(this.id) }, 'Download'), h('button', { type: 'button', class: 'rd-alt', onclick: () => this.close() }, 'Close'))));
    }
    toast(t) { clearTimeout(this.toastEnd); this.live.replaceChildren(h('div', { class: 'rd-toast' }, t)); this.toastEnd = setTimeout(() => this.live.replaceChildren(), 2200); }

    popup(el, x, y) {
        if (this.pop) this.pop.remove(); this.pop = el; if (!el) return;
        el.style.visibility = 'hidden'; this.root.append(el);
        const w = el.offsetWidth, t = el.offsetHeight; el.style.left = clamp(x - w / 2, 8, Math.max(8, innerWidth - w - 8)) + 'px'; el.style.top = (y - t - 12 > 8 ? y - t - 12 : Math.min(y + 28, innerHeight - t - 8)) + 'px'; el.style.visibility = '';
    }

    // ---- Bookmarks and highlights ----
    touch() { this.dirty = true; this.save(true); }
    bookmark() {
        const m = this.view.marked();
        if (m) this.marks.splice(this.marks.indexOf(m), 1); else this.marks.push({ ...this.view.bookmark(), Added: new Date().toISOString() });
        this.flag(); this.touch(); this.toast(m ? 'Bookmark removed' : 'Page bookmarked');
    }

    dots(now, on) { return Object.keys(COLOURS).map(k => h('button', { type: 'button', class: 'dot', title: 'Highlight in ' + k, 'aria-label': 'Highlight in ' + k, 'aria-pressed': String(now === k), style: '--c:' + COLOURS[k].replace('.38', '.95'), onclick: () => on(k) }, h('i'))); }
    async copy(text) {
        try { await navigator.clipboard.writeText(text); } catch (_) { const t = h('textarea', { style: 'position:fixed;opacity:0' }); t.value = text; this.root.append(t); t.select(); document.execCommand('copy'); t.remove(); }
        this.toast('Copied');
    }
    pickMenu(m, clear) {
        const end = () => { clear(); this.popup(null); };
        return h('div', { class: 'rd-pop', role: 'toolbar', 'aria-label': 'Selected text' }, this.dots(null, k => { this.marks.push({ ...m, Colour: k, Added: new Date().toISOString() }); this.view.paint(); this.touch(); end(); }),
            h('button', { type: 'button', class: 'tx', onclick: () => { this.copy(m.Text); end(); } }, 'Copy'), m.Text.length < 80 && h('button', { type: 'button', class: 'tx', onclick: () => { end(); this.panel('find', m.Text); } }, 'Search'));
    }
    markMenu(m) {
        return h('div', { class: 'rd-pop', role: 'toolbar', 'aria-label': 'Highlight' }, this.dots(m.Colour, k => { m.Colour = k; this.view.paint(); this.touch(); this.popup(null); }), h('button', { type: 'button', class: 'tx', onclick: () => { this.copy(m.Text); this.popup(null); } }, 'Copy'),
            h('button', { type: 'button', class: 'tx', onclick: () => { const n = prompt('Note for this highlight', m.Note || ''); if (n !== null) { m.Note = n.trim() || null; this.touch(); } this.popup(null); } }, m.Note ? 'Edit note' : 'Add note'),
            h('button', { type: 'button', class: 'tx', onclick: () => { this.marks.splice(this.marks.indexOf(m), 1); this.view.paint(); this.touch(); this.popup(null); } }, 'Remove'));
    }

    // ---- Side panels ----
    panel(what, arg) {
        const was = this.side && this.side.dataset.what;
        if (this.side) { this.side.remove(); this.side = null; }
        this.findRun = (this.findRun || 0) + 1; this.popup(null); clearTimeout(this.hint);
        if (!what || (was === what && !arg)) { this.root.focus(); return; }
        if (!this.view) return;
        const title = { toc: 'Contents', settings: 'Reading settings', find: 'Search in this book' }[what], body = h('div', { class: 'in' });
        const el = h('aside', { class: 'rd-side' + (what === 'toc' ? ' left' : ''), 'data-what': what, 'aria-label': title }, h('header', null, h('h2', null, title), h('button', { type: 'button', class: 'ic', title: 'Close', 'aria-label': 'Close', onclick: () => this.panel(null) }, icon('close'))), body);
        this.side = el; this.root.append(el);
        if (what === 'toc') this.lists(el, body); else if (what === 'settings') this.settings(body); else this.find(el, body, arg);
        const f = el.querySelector('input,[aria-current]') || el.querySelector('button'); if (f) { f.focus(); if (f.scrollIntoView) f.scrollIntoView({ block: 'center' }); }
    }

    lists(el, body) {
        const go = f => { this.remember(); if (innerWidth < 900) this.panel(null); f(); };
        const del = m => h('button', { type: 'button', class: 'ic', title: 'Remove', 'aria-label': 'Remove', onclick: () => { this.marks.splice(this.marks.indexOf(m), 1); this.touch(); this.flag(); if (this.view.paint) this.view.paint(); draw('marks'); } }, icon('close'));
        const none = t => h('p', { style: 'opacity:.75' }, t);
        const draw = which => {
            tabs.forEach(t => t.setAttribute('aria-pressed', String(t.dataset.t === which)));
            if (which === 'toc') {
                const l = this.view.contents();
                return body.replaceChildren(l.length ? h('ul', { class: 'rd-list' }, l.map(t => h('li', null, h('button', { type: 'button', style: `padding-left:${.6 + t.depth * 1.2}em`, 'aria-current': t.now ? 'true' : null, onclick: () => go(t.go) }, t.name)))) : none('This book has no table of contents. Use the slider to move around.'));
            }
            const l = this.marks.slice().sort((a, b) => a.Chapter - b.Chapter || a.Start - b.Start);
            body.replaceChildren(l.length ? h('ul', { class: 'rd-list' }, l.map(m => h('li', null, h('button', { type: 'button', onclick: () => go(() => this.view.goMark(m)) }, m.Type === 'highlight' ? h('q', { style: '--c:' + (COLOURS[m.Colour] || COLOURS.yellow).replace('.38', '.95') }, m.Text) : [icon('bookmark'), ' ', m.Text], m.Note && h('small', null, m.Note)), del(m))))
                : none(this.info.Kind === 'epub' ? 'Nothing here yet. Press B to bookmark a page, or select text to highlight it.' : 'Nothing here yet. Press B to bookmark a page.'));
            if (this.marks.some(m => m.Type === 'highlight')) body.append(h('button', { type: 'button', class: 'rd-alt', style: 'margin-top:1em', onclick: () => this.copy(l.filter(m => m.Type === 'highlight').map(m => '“' + m.Text + '”' + (m.Note ? '\n  ' + m.Note : '')).join('\n\n')) }, 'Copy all highlights'));
        };
        const tabs = [['toc', 'Contents'], ['marks', this.info.Kind === 'epub' ? 'Bookmarks and highlights' : 'Bookmarks']].map(([k, n]) => h('button', { type: 'button', 'data-t': k, onclick: () => draw(k) }, n));
        body.before(h('div', { class: 'rd-tabs' }, tabs));
        draw(this.view.contents().length || !this.marks.length ? 'toc' : 'marks');
    }

    find(el, body, q) {
        const box = h('input', { type: 'search', placeholder: 'Word or phrase', 'aria-label': 'Search in this book', enterkeyhint: 'search' }), state = h('p', { role: 'status', style: 'opacity:.75;margin:.2em 0 .8em' }), list = h('ul', { class: 'rd-list' });
        const run = async () => {
            const t = box.value.trim(), mine = ++this.findRun; list.replaceChildren(); if (t.length < 2) { state.textContent = t ? 'Type at least two letters.' : ''; return; }
            state.textContent = 'Searching…'; let n = 0;
            await this.view.search(t, r => { n++; list.append(h('li', null, h('button', { type: 'button', onclick: () => { this.remember(); if (innerWidth < 900) this.panel(null); r.go(); } }, h('small', null, r.where), '…' + r.before, h('mark', null, r.hit), r.after + '…'))); }, () => mine === this.findRun && !this.closed);
            if (mine === this.findRun) state.textContent = n ? (n >= 300 ? 'First 300 results' : n + (n === 1 ? ' result' : ' results')) : 'Nothing found.' + (this.info.Kind === 'pdf' ? ' Scanned PDFs hold pictures of text, which can’t be searched.' : '');
        };
        body.before(h('form', { class: 'rd-find', onsubmit: e => { e.preventDefault(); run(); } }, box, h('button', { type: 'submit', class: 'ic', title: 'Search', 'aria-label': 'Search' }, icon('search'))));
        body.append(state, list); if (q) { box.value = q; run(); }
    }

    keep() { const { view, zoom, ...s } = this.set; try { localStorage.setItem('booksPlugin.settings', JSON.stringify(s)); } catch (_) { /* private window */ } }
    change(k, v) {
        if (k === 'rtl') this.rtl = v; else this.set[k] = v;
        if (k === 'rtl' || k === 'view') { try { localStorage.setItem(this.group, JSON.stringify({ rtl: this.rtl, view: this.set.view })); } catch (_) { /* private window */ } }
        this.keep(); this.theme();
        if (k !== 'animate') this.view.refresh(k);
        if (this.side && this.side.dataset.what === 'settings') { const b = this.side.querySelector('.in'), y = b.scrollTop, f = document.activeElement && document.activeElement.dataset.k; b.replaceChildren(); this.settings(b); b.scrollTop = y; const n = f && b.querySelector(`[data-k="${f}"]`); if (n) n.focus(); }
    }

    settings(body) {
        const s = this.set, kind = this.info.Kind;
        const row = (name, ...k) => h('div', { class: 'rd-set', role: 'group', 'aria-label': name }, h('span', null, name), ...k);
        const pick = (name, key, list, now = s[key]) => row(name, h('div', { class: 'rd-pick' }, list.map(([v, t]) => h('button', { type: 'button', 'data-k': key + v, 'aria-pressed': String(now === v), onclick: () => this.change(key, v) }, t))));
        const step = (name, key, d, lo, hi, text) => row(name, h('div', { class: 'rd-step' }, [[-1, 'remove', 'Less'], [0], [1, 'add', 'More']].map(([x, ic, l]) => x ? h('button', { type: 'button', 'data-k': key + x, 'aria-label': `${l}: ${name}`, disabled: x < 0 ? s[key] <= lo : s[key] >= hi, onclick: () => this.change(key, clamp(Math.round((s[key] + x * d) * 100) / 100, lo, hi)) }, icon(ic)) : h('b', null, text(s[key])))));
        body.append(row('Colours', h('div', { class: 'rd-pick' }, Object.entries(THEMES).map(([k, t]) => h('button', { type: 'button', class: 'sw', 'data-k': 'theme' + k, 'aria-pressed': String(s.theme === k), style: `background:${t.bg};color:${t.fg}`, onclick: () => this.change('theme', k) }, t.name)))));
        if (kind === 'epub') body.append(step('Text size', 'size', 1, 12, 44, v => v + ''), pick('Font', 'font', Object.entries(FONTS).map(([k, f]) => [k, f[0]])), step('Line spacing', 'line', .1, 1.1, 2.4, v => v.toFixed(1)), step('Margins', 'margin', 1, 0, 4, v => ['Tiny', 'Narrow', 'Normal', 'Wide', 'Widest'][v]),
            pick('Layout', 'flow', [['pages', 'Pages'], ['scroll', 'Scroll']]), s.flow === 'pages' && pick('Pages side by side', 'columns', [['auto', 'Automatic'], ['one', 'One'], ['two', 'Two']]), pick('Straight right edge', 'justify', [[false, 'Off'], [true, 'On']]));
        else body.append(pick('Layout', 'view', [['single', 'One page'], ['double', 'Two pages'], ['strip', 'Scroll']]), pick('Reading direction', 'rtl', [[false, 'Left to right'], [true, 'Right to left (manga)']], this.rtl), pick('Fit', 'zoom', [[1, 'Whole page'], [0, 'Full width']]), step('Zoom', 'zoom', .25, .5, 4, v => v ? Math.round(v * 100) + '%' : 'Width'), kind === 'pdf' && pick('Dark pages', 'invert', [[false, 'Off'], [true, 'On']]));
        body.append(pick('Page turn animation', 'animate', [[true, 'On'], [false, 'Off']]));
        body.append(row('Keys', h('small', { style: 'opacity:.75;line-height:1.7;display:block' }, 'Arrow keys or Space turn pages · B bookmark · T contents', kind !== 'comic' && ' · / search', ' · + and − size · F full screen')));
        [...body.childNodes].forEach(n => { if (n.nodeType === 3) n.remove(); });
    }
}

let open = null;
export function read(id, again) { if (open && !open.closed) return; open = new Reader(id, again); return open.open(); }
export const current = () => open && !open.closed ? open : null;
