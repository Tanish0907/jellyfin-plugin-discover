package com.classicred.tv

import android.content.Intent
import android.content.pm.ResolveInfo
import android.graphics.drawable.Drawable
import android.net.Uri
import android.provider.Settings as AndroidSettings
import android.view.Gravity
import android.view.KeyEvent
import android.view.View
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.TextView
import androidx.leanback.widget.BaseGridView
import coil.load
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import org.json.JSONObject

/** The rows, with the title under the remote shown large above them. */
class ShelvesView(private val a: MainActivity, topSpace: Int) : FrameLayout(a) {
    private val back = Backdrop(a)
    private val logo = ImageView(a).apply { scaleType = ImageView.ScaleType.FIT_START; adjustViewBounds = true }
    private val title = a.text("", 30f, bold = true, lines = 2)
    private val facts = a.text("", 13f, MUTE)
    private val over = a.text("", 14f, 0xE0FFFFFF.toInt(), lines = 3)
    val grid = a.verticalGrid()
    val adapter = ShelfAdapter { show(it) }
    private var current = ""
    private var pending: Runnable? = null

    init {
        addView(back, fl(FULL, FULL))
        val head = FrameLayout(a).apply { addView(title, fl(FULL, WRAP, Gravity.BOTTOM)); addView(logo, fl(dp(250), dp(74), Gravity.BOTTOM)) }
        addView(a.column(head).apply { getChildAt(0).layoutParams = lp(FULL, dp(76)); addView(facts, lp(t = dp(10))); addView(over, lp(FULL, t = dp(8))) }, fl(dp(450), WRAP, l = dp(EDGE), t = dp(topSpace)))
        grid.windowAlignment = BaseGridView.WINDOW_ALIGN_LOW_EDGE; grid.windowAlignmentOffset = 0; grid.windowAlignmentOffsetPercent = BaseGridView.WINDOW_ALIGN_OFFSET_PERCENT_DISABLED
        grid.itemAlignmentOffsetPercent = BaseGridView.ITEM_ALIGN_OFFSET_PERCENT_DISABLED
        grid.verticalSpacing = dp(10); grid.setPadding(0, 0, 0, dp(40)); grid.clipChildren = true; grid.itemAnimator = null; grid.adapter = adapter
        addView(grid, fl(FULL, FULL, t = dp(topSpace + 188)))
    }

    fun show(c: Card) {
        if (c.key == current) return
        current = c.key; pending?.let { removeCallbacks(it) }
        // Waits a moment, so racing along a row doesn't load every picture on the way.
        pending = Runnable {
            title.text = c.name; facts.text = c.facts.ifEmpty { c.sub }; over.text = c.overview ?: ""
            title.visibility = View.VISIBLE; logo.load(c.logo) { listener(onSuccess = { _, _ -> title.visibility = View.INVISIBLE }) }
            back.show(c.backdrop)
        }.also { postDelayed(it, 160) }
    }

    fun set(shelves: List<Shelf>) {
        val had = grid.hasFocus()
        if (!adapter.set(shelves)) return
        if (shelves.isEmpty()) current = "" else if (!had) shelves[0].cards.firstOrNull()?.let { show(it) }
        if (had) grid.post { if (!grid.hasFocus()) grid.requestFocus() }
    }
}

class HomeScreen(a: MainActivity) : Screen(a) {
    private val library = Library(a)
    private val rows = ShelvesView(a, 78)
    private val note = a.text("", 14f, MUTE, lines = 3)
    private val clock = a.text("", 15f, MUTE)
    private val nav = a.line()
    private var job: Job? = null
    private var loadedAt = 0L
    private var refreshes = 0
    private val shelves = linkedMapOf<String, Shelf>()
    private val order = listOf("resume", "next", "you", "latest", "libraries", "apps")

    override val view = FrameLayout(a).apply {
        setBackgroundColor(BG)
        addView(rows, fl(FULL, FULL))
        nav.addView(ImageView(a).apply { setImageResource(R.drawable.icon) }, lp(dp(30), dp(30), r = dp(14)))
        fun item(name: String, go: () -> Unit) = nav.addView(a.button(name, size = 14f) { go() }.apply { setPadding(dp(13), dp(7), dp(13), dp(7)) }, lp(r = dp(8)))
        item("Search") { signedIn { a.push(SearchScreen(a)) } }
        item("Movies") { signedIn { a.push(GridScreen(a, "Movies", null, "Movie")) } }
        item("Shows") { signedIn { a.push(GridScreen(a, "Shows", null, "Series")) } }
        item("My List") { signedIn { a.push(GridScreen(a, "My List", null, "Movie,Series,Episode", favourites = true)) } }
        item("Downloads") { signedIn { a.push(DownloadsScreen(a)) } }
        item("Settings") { a.push(Settings(a).menu()) }
        addView(nav, fl(WRAP, WRAP, l = dp(EDGE), t = dp(22)))
        addView(clock, fl(WRAP, WRAP, Gravity.TOP or Gravity.END, t = dp(32), r = dp(EDGE)))
        addView(note, fl(dp(620), WRAP, l = dp(EDGE), t = dp(196)))
    }

    private fun signedIn(go: () -> Unit) { if (Api.signedIn) go() else a.push(SignInScreen(a)) }

    override fun shown(again: Boolean) {
        scope.launchClock()
        showApps()
        val stale = System.currentTimeMillis() - loadedAt > 10 * 60_000
        if (!again || stale || loadedAt == 0L) load() else if (Api.signedIn) task({}) { continueWatching(); publish() }
    }
    private var ticking: Job? = null
    private fun kotlinx.coroutines.CoroutineScope.launchClock() {
        ticking?.cancel(); ticking = this@HomeScreen.task { while (true) { clock.text = android.text.format.DateFormat.getTimeFormat(a).format(java.util.Date()); delay(5000) } }
    }
    override fun hidden() { ticking?.cancel() }
    override fun focus() { if (rows.adapter.itemCount == 0 || !rows.grid.requestFocus()) nav.getChildAt(1).requestFocus() }
    fun toTop() { rows.adapter.forget(); rows.grid.scrollToPosition(0); rows.grid.selectedPosition = 0; rows.grid.requestFocus(); load() }
    override fun back(): Boolean {
        if (rows.grid.hasFocus() && rows.grid.selectedPosition > 0) { rows.grid.smoothScrollToPosition(0); rows.grid.selectedPosition = 0; return true }
        return false
    }

    fun load() {
        job?.cancel()
        if (!Api.signedIn) { shelves.keys.retainAll { it == "apps" }; publish(); note.text = "Sign in to Jellyfin to see your films and shows here. Your apps are below."; return }
        job = task({ say ->
            note.text = if (shelves.keys.all { it == "apps" }) say else ""; loadedAt = 0
            // A launcher often starts before the network does, so keep trying quietly.
            task { delay(if (refreshes++ < 5) 5000 else 30000); load() }
        }) {
            if (shelves.keys.all { it == "apps" }) note.text = "Loading…"
            coroutineScope {
                continueWatching(); note.text = ""; publish()
                val you = async { runCatching { Api.get("/ForYou/Rows") }.getOrNull() }
                val views = Api.get("/UserViews", "userId" to Api.userId).list("Items")
                val latest = views.filter { it.str("CollectionType") in listOf("movies", "tvshows") }.map { v ->
                    async { runCatching { v to Api.getList("/Items/Latest", "userId" to Api.userId, "parentId" to v.getString("Id"), "limit" to 20, "fields" to Library.FIELDS) }.getOrNull() }
                }.mapNotNull { it.await() }
                shelves.keys.removeAll { it.startsWith("latest") }
                latest.forEach { (v, items) -> if (items.isNotEmpty()) shelves["latest" + v.getString("Id")] = Shelf("latest" + v.getString("Id"), "New in ${v.str("Name")}", items.map { library.card(it) }) }
                // Photos, music and books need their own players, which this app doesn't have.
                val open = views.filter { it.str("CollectionType") !in listOf("music", "books", "photos", "livetv", "homevideos") }
                if (open.isNotEmpty()) shelves["libraries"] = Shelf("libraries", "Your libraries", open.map { library.card(it, wide = true) })
                publish()
                you.await()?.let { r ->
                    shelves.keys.removeAll { it.startsWith("you") }
                    val top = r.list("Featured")
                    if (top.isNotEmpty()) shelves["you-top"] = Shelf("you-top", "For you", top.map { library.suggestion(it) })
                    r.list("Rows").forEach { row -> shelves["you" + row.str("Id")] = Shelf("you" + row.str("Id"), row.str("Name") ?: "", row.list("Items").map { library.suggestion(it) }) }
                }
                loadedAt = System.currentTimeMillis(); refreshes = 0; publish()
                if (shelves.keys.all { it == "apps" }) note.text = "Nothing to show yet. Add films or shows to Jellyfin."
            }
        }
    }

    private suspend fun continueWatching() = coroutineScope {
        // Streams stay in this list after they have ended. Running ones are under Downloads.
        val resume = async { Api.get("/UserItems/Resume", "userId" to Api.userId, "limit" to 20, "mediaTypes" to "Video", "fields" to Library.FIELDS).list("Items").filter { it.str("ChannelId") == null } }
        val next = async { Api.get("/Shows/NextUp", "userId" to Api.userId, "limit" to 20, "enableResumable" to false, "fields" to Library.FIELDS).list("Items") }
        val r = resume.await(); val n = next.await()
        if (r.isEmpty()) shelves.remove("resume") else shelves["resume"] = Shelf("resume", "Continue watching", r.map { library.card(it, wide = true, direct = true) })
        if (n.isEmpty()) shelves.remove("next") else shelves["next"] = Shelf("next", "Next episodes", n.map { library.card(it, wide = true, direct = true) })
    }

    /** Whether the remote still has to be moved to the rows, because they weren't there yet when the page opened. */
    private var toRows = true
    private fun publish() {
        rows.set(shelves.values.sortedBy { s -> order.indexOfFirst { s.id.startsWith(it) } })
        if (toRows && Api.signedIn && shelves.keys.any { it != "apps" } && nav.getChildAt(1).isFocused) rows.grid.post { rows.grid.scrollToPosition(0); rows.grid.selectedPosition = 0; rows.grid.requestFocus() }
        if (shelves.keys.any { it != "apps" }) toRows = false
    }

    private fun showApps() = task({}) {
        val cards = withContext(Dispatchers.Default) { Apps.list(a) }
        if (cards.isEmpty()) shelves.remove("apps") else shelves["apps"] = Shelf("apps", "Apps", cards)
        publish()
    }
}

/** The other apps on the TV. */
object Apps {
    private val art = HashMap<String, Drawable?>()

    fun list(a: MainActivity): List<Card> {
        val pm = a.packageManager
        fun find(category: String): List<ResolveInfo> = pm.queryIntentActivities(Intent(Intent.ACTION_MAIN).addCategory(category), 0)
        val tv = find(Intent.CATEGORY_LEANBACK_LAUNCHER); val have = tv.map { it.activityInfo.packageName }.toSet()
        val all = (tv + find(Intent.CATEGORY_LAUNCHER).filter { it.activityInfo.packageName !in have }).filter { it.activityInfo.packageName != a.packageName }.distinctBy { it.activityInfo.packageName + it.activityInfo.name }
        return all.sortedBy { it.loadLabel(pm).toString().lowercase() }.map { r ->
            val i = r.activityInfo; val key = i.packageName + "/" + i.name
            val banner = synchronized(art) { art.getOrPut(key) { runCatching { i.loadBanner(pm) ?: i.applicationInfo.loadBanner(pm) }.getOrNull() } }
            val picture = banner ?: synchronized(art) { art.getOrPut("$key#icon") { runCatching { r.loadIcon(pm) }.getOrNull() } }
            val name = r.loadLabel(pm).toString()
            Card("app:$key", name, wide = true, drawable = { picture?.constantState?.newDrawable(a.resources) ?: picture }, fitImage = banner == null, facts = "Hold OK for more", onMenu = { menu(a, name, i.packageName) }) {
                val go = Intent(Intent.ACTION_MAIN).setClassName(i.packageName, i.name).addFlags(Intent.FLAG_ACTIVITY_RESET_TASK_IF_NEEDED)
                if (!a.open(go)) a.toast("$name couldn't be opened.")
            }
        }
    }

    private fun menu(a: MainActivity, name: String, pkg: String) = a.push(Picker(a, name, listOf("App info" to "Storage, permissions and stop", "Uninstall" to "Android asks you to confirm")) {
        val uri = Uri.parse("package:$pkg")
        a.open(if (it == 0) Intent(AndroidSettings.ACTION_APPLICATION_DETAILS_SETTINGS, uri) else Intent(Intent.ACTION_DELETE, uri))
    })
}

class Settings(private val a: MainActivity) {
    fun menu(): Screen {
        val list = ArrayList<Triple<String, String, () -> Unit>>()
        list += Triple("TV settings", "Network, sound, picture and more") { if (!a.open(Intent(AndroidSettings.ACTION_SETTINGS))) a.toast("This TV's settings couldn't be opened.") }
        if (a.offeredAsHome() && !a.isHome()) list += Triple("Finish setting up the home screen", "The Home button still opens the TV's own screen") { useAsHome() }
        if (a.offeredAsHome()) list += Triple("Stop using as home screen", "The TV goes back to its own home screen") { a.offerAsHome(false); a.toast("The TV's own home screen is back.") }
        else list += Triple("Use as home screen", "Opens this app with the remote's Home button") { useAsHome() }
        if (Api.signedIn) list += Triple("Sign out", "${Api.userName} · ${Api.base.substringAfter("://")}") { a.home.task { Api.signOut(); a.home.load(); a.push(SignInScreen(a)) } }
        else list += Triple("Sign in to Jellyfin", "") { a.push(SignInScreen(a)) }
        return Picker(a, "Settings", list.map { it.first to it.second }, note = "Classic Red TV ${BuildConfig.VERSION_NAME}") { list[it].third() }
    }

    private fun useAsHome() {
        a.offerAsHome(true)
        if (a.isHome()) return a.toast("Done. The Home button opens this screen now.")
        a.push(Picker(a, "Use as home screen", listOf("1. Allow the Home button" to "Scroll down to Services and turn on “Classic Red TV home button”", "2. Choose the home app" to "Only if the first one isn't enough", "Cancel" to ""),
            note = "TVs keep the Home button for their own home screen until you allow this. It can't read your screen or what you type.") {
            when (it) {
                0 -> if (!a.open(Intent(AndroidSettings.ACTION_ACCESSIBILITY_SETTINGS), Intent(AndroidSettings.ACTION_SETTINGS))) a.toast("Open the TV's settings and look for Accessibility.")
                1 -> if (!a.open(Intent(AndroidSettings.ACTION_HOME_SETTINGS))) a.toast("This TV has no setting for the home app.")
                else -> a.offerAsHome(false)
            }
        })
    }
}
