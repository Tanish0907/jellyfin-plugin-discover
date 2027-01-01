package com.classicred.tv

import android.view.Gravity
import android.view.View
import android.widget.FrameLayout
import android.widget.TextView
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import org.json.JSONObject

fun size(bytes: Long) = when { bytes >= 1_000_000_000 -> "%.1f GB".format(bytes / 1e9); bytes >= 1_000_000 -> "%.0f MB".format(bytes / 1e6); else -> "%.0f kB".format(bytes / 1e3) }

/** A title that isn't in the library: find a release through the Discover plugin, then stream or download it. */
class DiscoverScreen(a: MainActivity, private val x: JSONObject) : Screen(a) {
    private val library = Library(a)
    private val kind = x.str("Kind") ?: "movie"
    private val series = kind == "series"
    private val name = x.str("Name") ?: ""
    private val year = x.int("Year")
    private var season: Int? = if (series) 1 else null
    private var episode: Int? = if (series) 1 else null
    private var jobId = ""
    private var releases = emptyList<JSONObject>()
    private var search: Job? = null
    override val view = TitleView(a)
    private val best: TextView = a.button("▶  Stream", primary = true) { pick(releases.firstOrNull { it.optBoolean("IsMatch") && !it.optBoolean("IsCam") && it.optInt("Seeders") > 0 }, true) }
    private val others: TextView = a.button("All releases") { list() }

    override fun shown(again: Boolean) {
        if (again) return
        show(JSONObject())
        view.buttons.addView(best, lp(r = a.dp(10))); view.buttons.addView(others, lp(r = a.dp(10)))
        if (series) {
            view.buttons.addView(a.button("Season 1  ▾") { b -> a.push(Picker(a, "Season", (1..30).map { "Season $it" to "" }, season!! - 1) { season = it + 1; b.text = "Season ${it + 1}  ▾"; find() }) }, lp(r = a.dp(10)))
            view.buttons.addView(a.button("Episode 1  ▾") { b -> a.push(Picker(a, "Episode", listOf("Whole season" to "") + (1..40).map { "Episode $it" to "" }, episode ?: 0) { episode = if (it == 0) null else it; b.text = if (it == 0) "Whole season  ▾" else "Episode $it  ▾"; find() }) }, lp(r = a.dp(10)))
        }
        view.buttons.addView(a.button("Not interested") { task { Api.post("/ForYou/Hide", json("Kind" to kind, "TmdbId" to x.str("TmdbId"), "Hidden" to true)); a.toast("$name won't be suggested again."); a.pop(this@DiscoverScreen); a.home.load() } })
        task({}) { show(Api.get("/DiscoverPlugin/Details", "tmdbId" to x.str("TmdbId"), "kind" to kind)) }
        find()
    }
    override fun focus() { best.requestFocus() }

    private fun show(d: JSONObject) {
        val minutes = d.int("Minutes") ?: 0
        val rating = if (!d.isNull("Rating")) d.optDouble("Rating") else if (!x.isNull("Rating")) x.optDouble("Rating") else 0.0
        view.show(name, "Not in your library yet", listOfNotNull(year?.toString(), d.str("Certificate"), if (minutes > 0) library.length(minutes) else null, if (rating > 0) "★ %.1f".format(rating) else null,
            d.optJSONArray("Genres").strings().take(3).joinToString(", ").ifEmpty { null }).joinToString("   ·   "), d.str("Overview") ?: x.str("Overview"), d.str("Backdrop") ?: x.str("Backdrop"), d.str("Logo") ?: x.str("Logo"))
    }

    private fun find() {
        search?.cancel(); releases = emptyList(); view.say("Looking for a release to stream…"); best.alpha = .5f
        search = task({ view.say(it) }) {
            jobId = Api.post("/DiscoverPlugin/Search", json("Kind" to kind, "Title" to name, "Year" to year, "Season" to season, "Episode" to episode)).getString("Id")
            while (true) {
                val s = Api.get("/DiscoverPlugin/Search/$jobId")
                releases = s.list("Results")
                val good = releases.firstOrNull { it.optBoolean("IsMatch") && !it.optBoolean("IsCam") && it.optInt("Seeders") > 0 }
                best.alpha = if (good != null) 1f else .5f
                val matches = releases.count { it.optBoolean("IsMatch") }
                view.say(when {
                    good != null -> "Best pick: " + describe(good) + if (s.optBoolean("Done")) "" else "   (still looking)"
                    !s.optBoolean("Done") -> "Looking for a release to stream…   ${s.optInt("Finished")} of ${s.optInt("Total")} sites checked"
                    matches > 0 -> "Only weak releases were found. See All releases."
                    else -> "No release was found. Try again later" + if (series) ", or another episode." else "."
                })
                if (s.optBoolean("Done")) break
                delay(1500)
            }
        }
    }

    private fun describe(r: JSONObject) = listOfNotNull(r.str("Resolution")?.let { if (it == "2160p") "4K" else it }, size(r.optLong("Size")), r.optInt("Seeders").let { if (it == 1) "1 seeder" else "$it seeders" },
        if (r.optBoolean("IsCam")) "cinema recording" else null).joinToString(" · ")

    private fun list() {
        val some = releases.filter { it.optBoolean("IsMatch") }.take(60)
        if (some.isEmpty()) return a.toast(if (search?.isActive == true) "Still looking…" else "No release was found.")
        a.push(Picker(a, "Releases", some.map { (it.str("Title") ?: "") to describe(it) }) { i ->
            a.push(Picker(a, some[i].str("Title") ?: "", listOf("Stream now" to "Starts after a short wait, then goes to your library", "Download" to "Goes to your library when it's finished"), note = describe(some[i])) { pick(some[i], it == 0) })
        })
    }

    private var adding = false
    private fun pick(r: JSONObject?, stream: Boolean) {
        if (r == null) return a.toast(if (search?.isActive == true) "Still looking for a release…" else "There's nothing good to stream. Try All releases.")
        if (adding) return
        if (stream && r.optInt("Seeders") < 1) return a.toast("Nobody is sharing this release right now.")
        adding = true; view.say("Adding…")
        task({ view.say(it); adding = false }) {
            val added = Api.post("/DiscoverPlugin/Add", json("JobId" to jobId, "ReleaseId" to r.str("Id"), "Kind" to kind, "Title" to name, "TmdbId" to (x.str("TmdbId") ?: ""), "Year" to year, "Season" to season, "Episode" to episode, "Stream" to stream, "Poster" to x.str("Poster")))
            adding = false; view.say(describe(r))
            if (stream) a.push(WaitScreen(a, added.getString("Tag"), name)) else { view.say("Downloading. It goes to your library when it's finished."); a.toast("Download started.") }
        }
    }
}

/** Waits until enough of a stream has arrived, then plays it. */
class WaitScreen(a: MainActivity, private val tag: String, private val name: String) : Screen(a) {
    private val text = a.text("Starting…", 17f, lines = 3)
    private val sub = a.text("", 14f, MUTE)
    private val bar = View(a).apply { setBackgroundColor(RED) }
    private val buttons = a.line()
    private var file: Int? = null
    private var job: Job? = null
    private val across = a.dp(480)
    override val view = FrameLayout(a).apply {
        setBackgroundColor(BG); isFocusable = true; defaultFocusHighlightEnabledOff()
        addView(a.column(a.text(name, 30f, bold = true, lines = 2), text, FrameLayout(a).apply { setBackgroundColor(SOFT); addView(bar, fl(0, FULL)) }, sub, buttons,
            a.text("You can go back. The download carries on and is added to your library when it finishes.", 13f, MUTE, lines = 3)).apply {
            listOf(0, 18, 14, 12, 16, 22).forEachIndexed { i, t -> getChildAt(i).layoutParams = lp(if (i == 4) WRAP else across, if (i == 2) dp(5) else WRAP, t = dp(t)) }
        }, fl(gravity = Gravity.CENTER))
    }
    private fun View.defaultFocusHighlightEnabledOff() { if (android.os.Build.VERSION.SDK_INT >= 26) defaultFocusHighlightEnabled = false }
    private var played = false

    override fun shown(again: Boolean) {
        // Coming back from the player: leave this page as well, rather than starting again.
        if (again && played) { view.post { a.pop(this) }; return }
        if (job?.isActive != true) poll()
    }
    override fun hidden() { job?.cancel() }

    private fun poll() {
        job?.cancel(); buttons.removeAllViews()
        job = task({ text.text = it }) {
            var failures = 0
            while (true) {
                val s = try { Api.post("/DiscoverPlugin/Watch/$tag", json("File" to file)) } catch (e: ApiError) {
                    if (++failures < 3) { delay(2000); continue }
                    text.text = e.message; sub.text = ""; buttons.addView(a.button("Try again", primary = true) { text.text = "Starting…"; poll() }); buttons.requestFocus(); return@task
                }
                failures = 0; val percent = s.optDouble("Percent", 0.0)
                bar.layoutParams = fl((across * percent.coerceIn(0.0, 1.0)).toInt(), FULL)
                sub.text = listOfNotNull(if (s.optLong("Speed") > 0) size(s.optLong("Speed")) + "/s" else if (s.str("State") == "ready") null else "Waiting for seeders", s.optInt("Seeds").let { if (it > 0) "$it connected" else null }).joinToString(" · ")
                when (s.str("State")) {
                    "choose" -> { val files = s.list("Files"); a.push(Picker(a, "What would you like to watch?", files.map { (it.str("Name") ?: "") to "" }) { file = files[it].int("Index"); poll() }); return@task }
                    "details" -> text.text = "Getting the file list…"
                    "buffering" -> text.text = "Loading the start of the video…  ${(100 * percent).toInt()}%"
                    "checking" -> text.text = "Almost ready…"
                    "ready" -> {
                        val go = { played = true; a.push(PlayerScreen(a, s.getString("ItemId"), called = name)) }
                        if (!s.optBoolean("Slow")) return@task go()
                        text.text = "This downloads slower than it plays, so it may pause to catch up. Waiting a few minutes helps."
                        if (buttons.childCount == 0) { buttons.addView(a.button("▶  Play now", primary = true) { go() }); buttons.requestFocus() }
                    }
                }
                delay(2000)
            }
        }
    }
}

class DownloadsScreen(a: MainActivity) : Screen(a) {
    private val rows = a.column()
    private val note = a.text("Loading…", 15f, MUTE, lines = 3)
    private var job: Job? = null
    private var tags = emptyList<String>()
    override val view = FrameLayout(a).apply {
        setBackgroundColor(BG); addView(a.text("Downloads", 26f, bold = true), fl(l = dp(EDGE), t = dp(28))); addView(note, fl(l = dp(EDGE), t = dp(90)))
        addView(android.widget.ScrollView(a).apply { addView(rows); isVerticalScrollBarEnabled = false; isFocusable = false; clipToPadding = false; setPadding(dp(EDGE), 0, dp(EDGE), dp(30)) }, fl(FULL, FULL, t = dp(80)))
        isFocusable = true
    }
    override fun shown(again: Boolean) { job?.cancel(); job = task({ note.text = it }) { while (true) { draw(Api.getList("/DiscoverPlugin/Downloads")); delay(4000) } } }
    override fun hidden() { job?.cancel() }
    override fun focus() { (rows.getChildAt(0) ?: view).requestFocus() }

    private fun state(d: JSONObject): String {
        val p = d.optDouble("Progress", 0.0); val s = d.str("State")
        return when {
            d.str("Status") == "imported" -> "In your library"
            d.str("Status") == "attention" -> d.str("Message") ?: "Needs attention"
            s == null -> "No longer downloading"
            Regex("^(paused|stopped)DL").containsMatchIn(s) -> "Paused · ${(100 * p).toInt()}%"
            p >= 1 -> "Finished, adding to your library…"
            else -> listOfNotNull(if (d.optBoolean("Builtin")) "Streaming" else null, "${(100 * p).toInt()}%", if (d.optLong("Speed") > 0) size(d.optLong("Speed")) + "/s" else "Waiting for seeders").joinToString(" · ")
        }
    }

    private fun draw(list: List<JSONObject>) {
        note.text = if (list.isEmpty()) "Nothing here yet. Streams and downloads you start show up here." else ""
        val now = list.map { it.getString("Tag") }
        if (now != tags) {
            tags = now; val had = view.findFocus() != null; val place = rows.indexOfChild(rows.focusedChild).coerceAtLeast(0); rows.removeAllViews()
            list.forEach { _ -> rows.addView(a.column(a.text("", 16f, bold = true), a.text("", 13f, MUTE, lines = 2)).apply {
                getChildAt(1).layoutParams = lp(t = dp(5)); isFocusable = true; isClickable = true; setPadding(dp(16), dp(12), dp(16), dp(12))
                background = android.graphics.drawable.StateListDrawable().apply { addState(intArrayOf(android.R.attr.state_focused), round(RED, dp(6).toFloat())); addState(intArrayOf(), round(0xFF1C1C1F.toInt(), dp(6).toFloat())) }
            }, lp(FULL, t = a.dp(8))) }
            if (had) (rows.getChildAt(place.coerceAtMost(rows.childCount - 1)) ?: view).requestFocus()
        }
        list.forEachIndexed { i, d ->
            val row = rows.getChildAt(i) as android.widget.LinearLayout
            (row.getChildAt(0) as TextView).text = (d.str("Title") ?: "") + (d.int("Year")?.let { "  ($it)" } ?: ""); (row.getChildAt(1) as TextView).text = state(d)
            row.setOnClickListener { act(d) }
        }
    }

    private fun act(d: JSONObject) {
        val tag = d.getString("Tag"); val title = d.str("Title") ?: ""; val s = d.str("State") ?: ""
        val can = ArrayList<Pair<String, () -> Unit>>()
        fun send(what: String) { task { Api.post("/DiscoverPlugin/Downloads/$tag/$what"); draw(Api.getList("/DiscoverPlugin/Downloads")) } }
        if (s.isNotEmpty() && d.str("Kind") in listOf("movie", "series")) can += "Watch" to { a.push(WaitScreen(a, tag, title)) }
        if (d.str("Status") == "downloading" && s.isNotEmpty() && d.optDouble("Progress") < 1) { val paused = Regex("^(paused|stopped)").containsMatchIn(s); can += (if (paused) "Resume" else "Pause") to { send(if (paused) "resume" else "pause") } }
        if (d.str("Status") == "attention") can += "Try again" to { send("retry") }
        can += "Remove from this list" to { a.push(Picker(a, "Remove “$title”?", listOf("Keep it" to "", "Remove" to ""), note = "It is removed from this list and from qBittorrent. Downloaded files stay on the drive.") { if (it == 1) send("remove") }) }
        a.push(Picker(a, title, can.map { it.first to "" }, note = state(d)) { can[it].second() })
    }
}
