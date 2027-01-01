package com.classicred.tv

import android.graphics.Color
import android.text.InputType
import android.view.Gravity
import android.view.KeyEvent
import android.view.View
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import androidx.leanback.widget.BaseGridView
import coil.load
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import org.json.JSONObject

private fun MainActivity.field(hint: String, type: Int, done: () -> Unit) = EditText(this).apply {
    // One line first: setting it after the type would show passwords in plain letters.
    isSingleLine = true; this.hint = hint; inputType = type; textSize = 17f; setTextColor(Color.WHITE); setHintTextColor(0x80FFFFFF.toInt())
    // The keyboard covers half the screen, so it only opens when OK is pressed.
    showSoftInputOnFocus = false
    imeOptions = EditorInfo.IME_ACTION_DONE or EditorInfo.IME_FLAG_NO_EXTRACT_UI
    setPadding(dp(16), dp(11), dp(16), dp(11)); background = round(SOFT, dp(6).toFloat(), 0)
    setOnFocusChangeListener { _, on -> background = round(SOFT, dp(6).toFloat(), if (on) dp(2) else 0) }
    setOnClickListener { (getSystemService(android.content.Context.INPUT_METHOD_SERVICE) as InputMethodManager).showSoftInput(this, 0) }
    setOnEditorActionListener { v, _, e -> if (e == null || e.action == KeyEvent.ACTION_DOWN) { (getSystemService(android.content.Context.INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(v.windowToken, 0); done() }; true }
}

class SignInScreen(a: MainActivity) : Screen(a) {
    private val body = a.column()
    private var poll: Job? = null
    private var typed = Api.base.substringAfter("http://")
    override val view = FrameLayout(a).apply {
        setBackgroundColor(BG)
        addView(ImageView(a).apply { setImageResource(R.drawable.banner) }, fl(dp(240), dp(135), Gravity.CENTER_VERTICAL or Gravity.START, l = dp(70)))
        addView(body, fl(dp(440), WRAP, Gravity.TOP or Gravity.END, r = dp(80), t = dp(56)))
    }

    init { servers() }
    override fun focus() { ((0 until body.childCount).map { body.getChildAt(it) }.firstOrNull { it.isFocusable && it !is EditText } ?: body).requestFocus() }
    private fun fill(title: String, note: String?, vararg views: View) {
        body.removeAllViews(); body.addView(a.text(title, 26f, bold = true, lines = 2))
        if (note != null) body.addView(a.text(note, 14f, MUTE, lines = 5), lp(t = a.dp(10)))
        views.forEach { body.addView(it, lp(FULL, t = a.dp(12))) }
        if (view.isAttachedToWindow) focus()
    }

    private fun servers() {
        poll?.cancel()
        val say = a.text("Looking for Jellyfin on your network…", 14f, MUTE, lines = 4)
        lateinit var box: EditText
        box = a.field("Or type its address, like 192.168.1.20", InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI) { connect(box.text.toString(), say) }
        box.setText(typed)
        val go = a.button("Connect", primary = true) { connect(box.text.toString(), say) }
        val found = a.column()
        fill("Connect to Jellyfin", null, say, found, box, go)
        task({ say.text = it }) {
            val list = Api.nearby()
            say.text = if (list.isEmpty()) "No server answered by itself. Type its address below." else "Choose your server."
            list.forEachIndexed { i, (url, name) -> val b = a.button("$name   ${url.substringAfter("://")}") { connect(url, say) }; found.addView(b, lp(FULL, t = a.dp(4))); if (i == 0 && go.isFocused) b.requestFocus() }
        }
    }

    private fun connect(address: String, say: android.widget.TextView) {
        if (address.isBlank()) { say.text = "Type the address first."; return }
        say.text = "Connecting…"; typed = address.substringAfter("http://")
        task({ say.text = it }) {
            val server = Api.findServer(address)
            val quick = runCatching { Api.call("GET", "/QuickConnect/Enabled", server = server) }.getOrNull() == true
            if (quick) code(server) else password(server)
        }
    }

    private fun code(server: String) {
        poll?.cancel()
        val number = a.text("······", 46f, bold = true).apply { letterSpacing = .2f }
        val say = a.text("Waiting for you to approve it…", 13f, MUTE, lines = 3)
        fill("Sign in with your phone", "On a phone or computer where Jellyfin is open, choose your profile picture, then Quick Connect, and enter this code:", number, say,
            a.button("Use a password instead") { password(server) }, a.button("Different server") { servers() })
        poll = task({ say.text = it }) {
            while (true) {
                val q = Api.call("POST", "/QuickConnect/Initiate", server = server) as JSONObject
                number.text = q.str("Code"); val secret = q.getString("Secret")
                while (true) {
                    delay(2500)
                    val s = try { Api.call("GET", "/QuickConnect/Connect", mapOf("secret" to secret), server = server) as JSONObject } catch (e: ApiError) { if (e.code == 404) break else if (e.code == 0) continue else throw e }
                    if (s.optBoolean("Authenticated")) return@task finish(server, Api.call("POST", "/Users/AuthenticateWithQuickConnect", body = json("Secret" to secret), server = server) as JSONObject)
                }
            }
        }
    }

    private fun password(server: String) {
        poll?.cancel()
        val say = a.text("", 13f, MUTE, lines = 3)
        lateinit var name: EditText; lateinit var pass: EditText
        fun go() {
            say.text = "Signing in…"
            task({ say.text = it }) {
                val r = try { Api.call("POST", "/Users/AuthenticateByName", body = json("Username" to name.text.toString().trim(), "Pw" to pass.text.toString()), server = server) as JSONObject }
                catch (e: ApiError) { throw if (e.code == 401) ApiError(401, "That name and password don't match.") else e }
                finish(server, r)
            }
        }
        name = a.field("User name", InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS) { pass.requestFocus() }
        pass = a.field("Password", InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD) { go() }
        fill("Sign in", server.substringAfter("://"), name, pass, a.button("Sign in", primary = true) { go() }, say, a.button("Different server") { servers() })
    }

    private fun finish(server: String, r: JSONObject) { Api.signIn(server, r); a.toast("Signed in as ${Api.userName}."); a.pop(this); a.home.load() }
}

/** All films, all shows, My List, or the contents of a library or folder. */
class GridScreen(a: MainActivity, title: String, private val parent: String?, private val types: String? = null, private val favourites: Boolean = false) : Screen(a) {
    private val library = Library(a)
    private val sorts = listOf("A to Z" to "SortName", "Newest first" to "DateCreated", "Best rated" to "CommunityRating", "Latest release" to "PremiereDate", "Random" to "Random")
    private var sort = 0
    private var total = -1
    private var loading: Job? = null
    private val note = a.text("Loading…", 15f, MUTE, lines = 3)
    private val grid = a.verticalGrid()
    private val adapter = CardAdapter(nearEnd = { more() })
    override val view = FrameLayout(a).apply {
        setBackgroundColor(BG)
        addView(a.line(a.text(title, 26f, bold = true)).apply {
            addView(a.button("Sort: ${sorts[0].first}", size = 13f) { b -> a.push(Picker(a, "Sort by", sorts.map { it.first to "" }, sort) { sort = it; b.text = "Sort: ${sorts[it].first}"; restart() }) }, lp(l = dp(22)))
        }, fl(l = dp(EDGE), t = dp(24)))
        grid.setNumColumns(6); grid.horizontalSpacing = dp(28); grid.verticalSpacing = dp(18); grid.setPadding(dp(EDGE), dp(14), dp(EDGE), dp(40)); grid.clipChildren = true; grid.itemAnimator = null; grid.adapter = adapter
        addView(grid, fl(FULL, FULL, t = dp(74))); addView(note, fl(l = dp(EDGE), t = dp(110)))
    }
    override fun shown(again: Boolean) { if (!again) more() }
    override fun focus() { if (!grid.requestFocus() || !grid.hasFocus()) view.requestFocus() }
    private fun restart() { loading?.cancel(); loading = null; total = -1; adapter.set(emptyList()); note.text = "Loading…"; more() }

    private fun more() {
        if (loading?.isActive == true || total in 0..adapter.cards.size) return
        loading = task({ note.text = it }) {
            val by = sorts[sort].second
            val r = Api.get("/Items", "userId" to Api.userId, "parentId" to parent, "recursive" to (types != null), "includeItemTypes" to types, "isFavorite" to (if (favourites) true else null),
                "sortBy" to (if (by == "SortName") "IsFolder,SortName" else by), "sortOrder" to (if (sort in 1..3) "Descending" else "Ascending"), "startIndex" to adapter.cards.size, "limit" to 60, "fields" to Library.FIELDS)
            val items = r.list("Items")
            total = if (items.isEmpty() || by == "Random") adapter.cards.size + items.size else r.optInt("TotalRecordCount")
            val first = adapter.cards.isEmpty()
            adapter.set(adapter.cards + items.map { library.card(it) })
            note.text = if (adapter.cards.isEmpty()) (if (favourites) "Nothing here yet. Choose “+ My List” on any title to keep it here." else "Nothing here yet.") else ""
            if (first && adapter.cards.isNotEmpty() && view.visibility == View.VISIBLE) grid.post { grid.requestFocus() }
        }
    }
}

class SearchScreen(a: MainActivity) : Screen(a) {
    private val library = Library(a)
    private val rows = a.verticalGrid()
    private val adapter = ShelfAdapter { }
    private val note = a.text("Search your library and everything you could stream.", 15f, MUTE, lines = 3)
    private var job: Job? = null
    private val box: EditText = a.field("Film or show", InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS) { search() }
    override val view = FrameLayout(a).apply {
        setBackgroundColor(BG)
        addView(a.line(box).apply { box.layoutParams = lp(dp(520)); addView(a.button("Search", primary = true) { search() }, lp(l = dp(12))) }, fl(l = dp(EDGE), t = dp(24)))
        rows.verticalSpacing = dp(12); rows.setPadding(0, dp(6), 0, dp(30)); rows.clipChildren = true; rows.itemAnimator = null; rows.adapter = adapter
        addView(rows, fl(FULL, FULL, t = dp(88))); addView(note, fl(dp(620), WRAP, l = dp(EDGE), t = dp(104)))
    }
    override fun focus() { box.requestFocus() }

    private fun search() {
        val q = box.text.toString().trim(); if (q.isEmpty()) return
        job?.cancel(); note.text = "Searching…"; adapter.set(emptyList()); adapter.forget()
        job = task({ note.text = it }) {
            coroutineScope {
                // Discover is for administrators, so for others these two simply stay empty.
                var problem: String? = null
                fun found(kind: String) = async { try { Api.getList("/DiscoverPlugin/Titles", "query" to q, "kind" to kind) } catch (e: ApiError) { if (e.code == 422) problem = e.message; emptyList() } }
                val films = found("movie"); val series = found("series")
                val mine = Api.get("/Items", "userId" to Api.userId, "searchTerm" to q, "recursive" to true, "includeItemTypes" to "Movie,Series,Episode", "limit" to 30, "fields" to Library.FIELDS).list("Items")
                val shelves = ArrayList<Shelf>()
                fun add(id: String, name: String, cards: List<Card>) { if (cards.isNotEmpty()) { shelves += Shelf(id, name, cards); val move = box.hasFocus() || !view.hasFocus(); adapter.set(shelves.toList()); note.text = ""; if (move) rows.post { rows.requestFocus() } } }
                add("mine", "In your library", mine.map { library.card(it) })
                add("films", "Films", films.await().map { library.suggestion(it) })
                add("series", "Shows", series.await().map { library.suggestion(it) })
                if (shelves.isEmpty()) note.text = problem ?: "Nothing found for “$q”."
            }
        }
    }
}

/** Shared layout of a title's page: picture, facts, buttons, and one row below. */
open class TitleView(a: MainActivity) : FrameLayout(a) {
    private val back = Backdrop(a)
    private val logo = ImageView(a).apply { scaleType = ImageView.ScaleType.FIT_START }
    private val title = a.text("", 32f, bold = true, lines = 2)
    private val eyebrow = a.text("", 14f, MUTE)
    private val facts = a.text("", 14f, MUTE)
    private val over = a.text("", 15f, 0xE6FFFFFF.toInt(), lines = 5)
    val buttons = a.line()
    val status = a.text("", 13f, MUTE, lines = 2)
    val extra = a.line()
    val below = FrameLayout(a).apply { clipChildren = false; clipToPadding = false }
    init {
        clipChildren = false; clipToPadding = false; setBackgroundColor(BG); addView(back, fl(FULL, FULL))
        val head = FrameLayout(a).apply { addView(title, fl(FULL, WRAP, Gravity.BOTTOM)); addView(logo, fl(dp(300), dp(88), Gravity.BOTTOM)) }
        addView(a.column(head, eyebrow, facts, over, buttons, status, extra, below).apply {
            head.layoutParams = lp(dp(500), dp(92)); eyebrow.layoutParams = lp(l = 0, t = dp(8)); facts.layoutParams = lp(dp(640), t = dp(6)); over.layoutParams = lp(dp(500), t = dp(10))
            buttons.layoutParams = lp(t = dp(16)); status.layoutParams = lp(dp(560), t = dp(9)); extra.layoutParams = lp(t = dp(4)); below.layoutParams = lp(FULL, WRAP, l = -dp(EDGE), t = dp(4))
        }, fl(FULL, FULL, l = dp(EDGE), t = dp(34)))
        status.visibility = View.GONE
    }
    fun show(name: String, sub: String?, f: String, overview: String?, backdrop: String?, logoUrl: String?) {
        title.text = name; title.visibility = View.VISIBLE; eyebrow.text = sub; eyebrow.visibility = if (sub.isNullOrEmpty()) View.GONE else View.VISIBLE
        facts.text = f; over.text = overview ?: "No description yet."
        if (backdrop != null) back.show(backdrop)
        logo.load(logoUrl) { listener(onSuccess = { _, _ -> title.visibility = View.INVISIBLE }) }
    }
    fun say(s: String?) { status.text = s; status.visibility = if (s.isNullOrEmpty()) View.GONE else View.VISIBLE }
}

/** A film, show or episode in the library. */
class DetailsScreen(a: MainActivity, private val id: String) : Screen(a) {
    private val library = Library(a)
    override val view = TitleView(a)
    private var item = JSONObject()
    private var seasons = emptyList<JSONObject>()
    private var season = 0
    private val grid = a.horizontalGrid()
    private val cards = CardAdapter()

    override fun shown(again: Boolean) {
        if (!again) {
            view.say("Loading…"); grid.setPadding(a.dp(EDGE), a.dp(8), a.dp(EDGE), a.dp(20)); grid.horizontalSpacing = a.dp(14); grid.itemAnimator = null; grid.adapter = cards
            grid.windowAlignment = BaseGridView.WINDOW_ALIGN_LOW_EDGE; grid.windowAlignmentOffset = a.dp(EDGE); grid.windowAlignmentOffsetPercent = BaseGridView.WINDOW_ALIGN_OFFSET_PERCENT_DISABLED
            grid.itemAlignmentOffsetPercent = BaseGridView.ITEM_ALIGN_OFFSET_PERCENT_DISABLED
            view.below.addView(grid, fl(FULL, WRAP)); grid.visibility = View.GONE
        }
        load()
    }
    override fun focus() { if (!view.buttons.requestFocus()) view.requestFocus() }

    private fun load() = task({ view.say(it) }) {
        item = Api.get("/Items/$id", "userId" to Api.userId); view.say(null)
        val type = item.str("Type"); val episode = type == "Episode"
        view.show((if (episode) item.str("SeriesName") else item.str("Name")) ?: "", if (episode) listOf(library.number(item), item.str("Name") ?: "").filter { it.isNotEmpty() }.joinToString("   ") else null,
            library.facts(item), item.str("Overview"), library.backdrop(item), library.logo(item))
        if (type == "Series") series() else { buttons(item); if (episode) neighbours() }
    }

    private fun buttons(play: JSONObject?, label: String? = null) {
        val had = view.buttons.hasFocus() || !view.hasFocus(); val place = view.buttons.indexOfChild(view.buttons.focusedChild).coerceAtLeast(0)
        view.buttons.removeAllViews()
        fun add(b: View) = view.buttons.addView(b, lp(r = a.dp(10)))
        val data = item.optJSONObject("UserData") ?: JSONObject()
        if (play != null) {
            val at = play.optJSONObject("UserData")?.optLong("PlaybackPositionTicks") ?: 0
            add(a.button((if (at > 0) "▶  Continue" else "▶  Play") + (label?.let { " $it" } ?: ""), primary = true) { a.push(PlayerScreen(a, play.getString("Id"))) })
            if (at > 0) add(a.button("From the start") { a.push(PlayerScreen(a, play.getString("Id"), fromStart = true)) })
        }
        fun toggle(path: String, key: String, on: String, off: String) {
            var state = data.optBoolean(key)
            add(a.button(if (state) on else off) { b -> task { Api.call(if (state) "DELETE" else "POST", "/$path/$id", mapOf("userId" to Api.userId)); state = !state; b.text = if (state) on else off } })
        }
        toggle("UserFavoriteItems", "IsFavorite", "✓  In My List", "+  My List")
        toggle("UserPlayedItems", "Played", "✓  Watched", "Mark watched")
        if (Api.canCaption && item.str("Type") != "Series") add(a.button("Find captions") { Captions(this, id) { load() }.choose() })
        if (had) view.buttons.getChildAt(place.coerceAtMost(view.buttons.childCount - 1))?.requestFocus()
    }

    private suspend fun series() = coroutineScope {
        val next = async { runCatching { Api.get("/Shows/NextUp", "userId" to Api.userId, "seriesId" to id, "limit" to 1, "enableResumable" to true).list("Items").firstOrNull() }.getOrNull() }
        val firstTime = seasons.isEmpty()
        seasons = Api.get("/Shows/$id/Seasons", "userId" to Api.userId).list("Items")
        val up = next.await()
        if (firstTime) season = seasons.indexOfFirst { it.str("Id") == up?.str("SeasonId") }.takeIf { it >= 0 } ?: seasons.indexOfFirst { (it.int("IndexNumber") ?: 0) > 0 }.coerceAtLeast(0)
        val eps = episodes()
        val play = up ?: eps.firstOrNull()
        buttons(play, play?.let { library.number(it) })
        if (seasons.isNotEmpty() && view.extra.childCount == 0) view.extra.addView(a.button("${seasons[season].str("Name")}  ▾", size = 14f) { b ->
            a.push(Picker(a, "Season", seasons.map { (it.str("Name") ?: "") to "" }, season) { season = it; b.text = "${seasons[it].str("Name")}  ▾"; task { episodes(); grid.scrollToPosition(0) } })
        }, lp(t = a.dp(6)))
        if (firstTime) eps.indexOfFirst { it.str("Id") == play?.str("Id") }.let { if (it > 0) grid.selectedPosition = it }
    }

    /** An empty row would still catch the remote, so it's only there when it has something in it. */
    private fun fill(eps: List<JSONObject>) { grid.visibility = if (eps.isEmpty()) View.GONE else View.VISIBLE; cards.set(eps.map { library.card(it, wide = true, inSeries = true) }) }

    private suspend fun episodes(): List<JSONObject> {
        if (seasons.isEmpty()) { view.say("No episodes yet."); return emptyList() }
        val eps = Api.get("/Shows/$id/Episodes", "userId" to Api.userId, "seasonId" to seasons[season].getString("Id"), "fields" to Library.FIELDS).list("Items").filter { it.str("LocationType") != "Virtual" }
        fill(eps); return eps
    }

    private suspend fun neighbours() {
        val eps = Api.get("/Shows/${item.str("SeriesId") ?: return}/Episodes", "userId" to Api.userId, "seasonId" to item.str("SeasonId"), "fields" to Library.FIELDS).list("Items").filter { it.str("LocationType") != "Virtual" }
        val first = cards.cards.isEmpty(); fill(eps)
        if (first) eps.indexOfFirst { it.str("Id") == id }.let { if (it > 0) grid.selectedPosition = it }
    }
}

/** Looks for captions online through the Captions plugin. */
class Captions(private val s: Screen, private val item: String, val added: () -> Unit) {
    private val languages = listOf("eng" to "English", "hin" to "Hindi", "tam" to "Tamil", "tel" to "Telugu", "ben" to "Bengali", "mar" to "Marathi", "jpn" to "Japanese", "kor" to "Korean", "spa" to "Spanish", "fre" to "French", "ger" to "German", "ita" to "Italian", "por" to "Portuguese", "rus" to "Russian", "ara" to "Arabic", "chi" to "Chinese")
    private val prefs = s.a.getSharedPreferences("captions", 0)

    fun choose() {
        val now = languages.indexOfFirst { it.first == prefs.getString("language", "eng") }.coerceAtLeast(0)
        s.a.push(Picker(s.a, "Captions in which language?", languages.map { it.second to "" }, now) { search(languages[it].first, languages[it].second) })
    }

    private fun search(code: String, name: String) {
        prefs.edit().putString("language", code).apply(); s.a.toast("Looking for $name captions…")
        s.task {
            val found = try { Api.get("/Captions/Search/$item", "language" to code).list("Results").take(30) } catch (e: ApiError) { throw if (e.code == 404) ApiError(404, "Captions can't be added to this video.") else e }
            if (found.isEmpty()) return@task s.a.toast("No $name captions found.")
            s.a.push(Picker(s.a, "$name captions", found.map { c -> (c.str("Name") ?: "Captions") to listOfNotNull(if (c.optBoolean("Exact")) "Made for this exact file" else null, if (c.optBoolean("HearingImpaired")) "Describes sounds too" else null, if (c.optBoolean("Forced")) "Foreign parts only" else null).joinToString(" · ") }, note = "The best match is first.") { i ->
                s.a.toast("Adding captions…")
                s.task {
                    Api.post("/Captions/Add/$item", null, "language" to code, "id" to found[i].str("Id"))
                    // Jellyfin needs a moment to notice the new file.
                    repeat(10) { delay(1000); if (Api.get("/Items/$item", "userId" to Api.userId).list("MediaStreams").any { it.str("Type") == "Subtitle" && it.optBoolean("IsExternal") }) { s.a.toast("Captions added."); added(); return@task } }
                    s.a.toast("Captions were saved. They show up once Jellyfin has read them."); added()
                }
            })
        }
    }
}
