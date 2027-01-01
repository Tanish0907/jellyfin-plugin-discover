package com.classicred.tv

import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.LayerDrawable
import android.graphics.drawable.StateListDrawable
import android.text.TextUtils
import android.view.Gravity
import android.view.KeyEvent
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.ScrollView
import android.widget.TextView
import androidx.leanback.widget.BaseGridView
import androidx.leanback.widget.HorizontalGridView
import androidx.leanback.widget.VerticalGridView
import androidx.recyclerview.widget.RecyclerView
import coil.load
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

const val BG = 0xFF111113.toInt()
const val RED = 0xFFE50914.toInt()
const val SOFT = 0x24FFFFFF
const val MUTE = 0xB3FFFFFF.toInt()
const val WRAP = ViewGroup.LayoutParams.WRAP_CONTENT
const val FULL = ViewGroup.LayoutParams.MATCH_PARENT
const val EDGE = 48

fun Context.dp(v: Number) = (v.toFloat() * resources.displayMetrics.density + .5f).toInt()
fun View.dp(v: Number) = context.dp(v)

fun round(color: Int, radius: Float, stroke: Int = 0, strokeColor: Int = Color.WHITE) = GradientDrawable().apply { setColor(color); cornerRadius = radius; if (stroke > 0) setStroke(stroke, strokeColor) }

fun Context.text(s: CharSequence?, size: Float = 14f, color: Int = Color.WHITE, bold: Boolean = false, lines: Int = 1) = TextView(this).apply {
    text = s; textSize = size; setTextColor(color); maxLines = lines; ellipsize = TextUtils.TruncateAt.END; includeFontPadding = false
    if (bold) typeface = Typeface.create("sans-serif-medium", Typeface.BOLD)
    if (lines > 1) setLineSpacing(0f, 1.2f)
}

fun lp(w: Int = WRAP, h: Int = WRAP, l: Int = 0, t: Int = 0, r: Int = 0, b: Int = 0, weight: Float = 0f) = LinearLayout.LayoutParams(w, h, weight).apply { setMargins(l, t, r, b) }
fun fl(w: Int = WRAP, h: Int = WRAP, gravity: Int = Gravity.TOP or Gravity.START, l: Int = 0, t: Int = 0, r: Int = 0, b: Int = 0) = FrameLayout.LayoutParams(w, h, gravity).apply { setMargins(l, t, r, b) }
fun Context.column(vararg views: View) = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; clipChildren = false; clipToPadding = false; views.forEach { addView(it) } }
fun Context.line(vararg views: View) = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; clipChildren = false; clipToPadding = false; views.forEach { addView(it) } }
fun Context.spinner() = ProgressBar(this).apply { indeterminateTintList = ColorStateList.valueOf(RED) }

/** White when the remote is on it, so it's always clear where you are. */
fun Context.button(label: String, primary: Boolean = false, size: Float = 15f, onClick: (TextView) -> Unit) = text(label, size, bold = true).apply {
    isFocusable = true; isClickable = true; gravity = Gravity.CENTER
    setPadding(dp(18), dp(10), dp(18), dp(10))
    background = StateListDrawable().apply {
        addState(intArrayOf(android.R.attr.state_focused), round(Color.WHITE, dp(6).toFloat()))
        addState(intArrayOf(), round(if (primary) RED else SOFT, dp(6).toFloat()))
    }
    setTextColor(ColorStateList(arrayOf(intArrayOf(android.R.attr.state_focused), intArrayOf()), intArrayOf(BG, Color.WHITE)))
    setOnClickListener { onClick(this) }
}

fun Context.verticalGrid() = LayoutInflater.from(this).inflate(R.layout.grid_v, null) as VerticalGridView
fun Context.horizontalGrid() = LayoutInflater.from(this).inflate(R.layout.grid_h, null) as HorizontalGridView

/** One poster, one app, or one thing to do. */
class Card(
    val key: String, val name: String, val sub: String = "", val image: String? = null, val wide: Boolean = false, val progress: Float = 0f,
    val backdrop: String? = null, val logo: String? = null, val overview: String? = null, val facts: String = "",
    val drawable: (() -> android.graphics.drawable.Drawable?)? = null, val fitImage: Boolean = false, val onMenu: (() -> Unit)? = null, val open: () -> Unit
) {
    fun same(o: Card) = key == o.key && name == o.name && sub == o.sub && image == o.image && progress == o.progress
}

class Shelf(val id: String, val name: String, val cards: List<Card>) {
    fun same(o: Shelf) = id == o.id && name == o.name && cards.size == o.cards.size && cards.zip(o.cards).all { (a, b) -> a.same(b) }
}

class CardView(context: Context) : LinearLayout(context) {
    private val art = FrameLayout(context)
    private val picture = ImageView(context)
    private val fallback = context.text("", 13f, MUTE, lines = 4).apply { gravity = Gravity.CENTER; setPadding(dp(8), dp(8), dp(8), dp(8)) }
    private val bar = View(context).apply { setBackgroundColor(RED) }
    private val track = FrameLayout(context).apply { setBackgroundColor(0x66FFFFFF); addView(bar) }
    private val title = context.text("", 13f)
    private val sub = context.text("", 11f, MUTE)
    private val ring = View(context).apply { background = round(0, dp(6).toFloat(), dp(3)); visibility = View.INVISIBLE }

    init {
        orientation = VERTICAL; isFocusable = true; isClickable = true; clipChildren = false
        art.clipToOutline = true
        art.background = round(0xFF26262A.toInt(), dp(6).toFloat())
        art.addView(fallback, fl(FULL, FULL)); art.addView(picture, fl(FULL, FULL)); art.addView(track, fl(FULL, dp(4), Gravity.BOTTOM, l = dp(8), r = dp(8), b = dp(8))); art.addView(ring, fl(FULL, FULL))
        addView(art); addView(title, lp(FULL, t = dp(7))); addView(sub, lp(FULL, t = dp(3)))
        setOnFocusChangeListener { _, on ->
            ring.visibility = if (on) View.VISIBLE else View.INVISIBLE
            animate().scaleX(if (on) 1.06f else 1f).scaleY(if (on) 1.06f else 1f).setDuration(130).start()
        }
    }

    fun bind(c: Card) {
        val w = dp(if (c.wide) 196 else 112); val h = dp(if (c.wide) 110 else 168)
        art.layoutParams = lp(w, h); layoutParams = (layoutParams ?: ViewGroup.MarginLayoutParams(w, WRAP)).also { it.width = w }
        title.text = c.name; sub.text = c.sub; sub.visibility = if (c.sub.isEmpty()) View.GONE else View.VISIBLE
        fallback.text = c.name
        picture.scaleType = if (c.fitImage) ImageView.ScaleType.FIT_CENTER else ImageView.ScaleType.CENTER_CROP
        val inset = if (c.fitImage) dp(if (c.wide) 18 else 10) else 0; picture.setPadding(inset, inset, inset, inset)
        val own = c.drawable?.invoke()
        if (own != null) picture.load(own) else picture.load(c.image) { size(w, h); listener(onStart = { fallback.visibility = View.VISIBLE }, onSuccess = { _, _ -> fallback.visibility = View.INVISIBLE }) }
        fallback.visibility = if (own != null) View.INVISIBLE else View.VISIBLE
        track.visibility = if (c.progress > 0) View.VISIBLE else View.GONE
        bar.layoutParams = fl(((w - dp(16)) * c.progress.coerceIn(0f, 1f)).toInt(), FULL)
        contentDescription = listOf(c.name, c.sub).filter { it.isNotEmpty() }.joinToString(", ")
        setOnClickListener { c.open() }
        setOnLongClickListener { c.onMenu?.invoke(); c.onMenu != null }
    }
}

class Holder(v: View) : RecyclerView.ViewHolder(v)

class CardAdapter(val onFocus: (Card) -> Unit = {}, val nearEnd: () -> Unit = {}) : RecyclerView.Adapter<Holder>() {
    var cards: List<Card> = emptyList(); private set
    fun set(new: List<Card>) {
        val old = cards; cards = new
        if (new.size > old.size && old.indices.all { old[it].same(new[it]) }) return notifyItemRangeInserted(old.size, new.size - old.size)
        if (old.size == new.size) { new.indices.forEach { if (!old[it].same(new[it])) notifyItemChanged(it, 0) } } else notifyDataSetChanged()
    }
    override fun getItemCount() = cards.size
    override fun onCreateViewHolder(p: ViewGroup, t: Int) = Holder(CardView(p.context))
    override fun onBindViewHolder(h: Holder, i: Int) {
        val v = h.itemView as CardView; v.bind(cards[i])
        val look = v.onFocusChangeListener as? Tracked ?: Tracked(v.onFocusChangeListener).also { v.onFocusChangeListener = it }
        look.then = { h.bindingAdapterPosition.takeIf { it in cards.indices }?.let { onFocus(cards[it]) } }
        if (i >= cards.size - 12) v.post { nearEnd() }
    }
    private class Tracked(val first: View.OnFocusChangeListener?) : View.OnFocusChangeListener {
        var then = {}
        override fun onFocusChange(v: View, on: Boolean) { first?.onFocusChange(v, on); if (on) then() }
    }
}

/** The rows of a home screen or a search. Remembers the place in every row. */
class ShelfAdapter(val onFocus: (Card) -> Unit) : RecyclerView.Adapter<Holder>() {
    var shelves: List<Shelf> = emptyList(); private set
    private val places = HashMap<String, Int>()
    private val pool = RecyclerView.RecycledViewPool()

    private class Row(val title: TextView, val grid: HorizontalGridView) { var id = "" }

    /** @return whether anything changed. */
    fun set(new: List<Shelf>): Boolean {
        val old = shelves
        if (old.size == new.size && old.indices.all { old[it].same(new[it]) }) { shelves = new; return false }
        shelves = new
        if (old.size == new.size && old.indices.all { old[it].id == new[it].id }) new.indices.forEach { if (!old[it].same(new[it])) notifyItemChanged(it, 0) }
        else if (new.size > old.size && old.indices.all { old[it].same(new[it]) }) notifyItemRangeInserted(old.size, new.size - old.size)
        else notifyDataSetChanged()
        return true
    }
    fun forget() = places.clear()
    override fun getItemCount() = shelves.size
    override fun onCreateViewHolder(p: ViewGroup, t: Int): Holder {
        val c = p.context; val title = c.text("", 17f, bold = true); val grid = c.horizontalGrid()
        grid.setPadding(c.dp(EDGE), c.dp(8), c.dp(EDGE), c.dp(8)); grid.horizontalSpacing = c.dp(12); grid.setRecycledViewPool(pool)
        grid.windowAlignment = BaseGridView.WINDOW_ALIGN_LOW_EDGE; grid.windowAlignmentOffset = c.dp(EDGE); grid.windowAlignmentOffsetPercent = BaseGridView.WINDOW_ALIGN_OFFSET_PERCENT_DISABLED
        grid.itemAlignmentOffsetPercent = BaseGridView.ITEM_ALIGN_OFFSET_PERCENT_DISABLED
        grid.itemAnimator = null
        val row = Row(title, grid)
        grid.adapter = CardAdapter({ card -> places[row.id] = grid.selectedPosition.coerceAtLeast(0); onFocus(card) })
        return Holder(c.column().apply {
            addView(title, lp(l = c.dp(EDGE))); addView(grid, lp(FULL, t = 0)); layoutParams = ViewGroup.MarginLayoutParams(FULL, WRAP); tag = row
            descendantFocusability = ViewGroup.FOCUS_AFTER_DESCENDANTS
        })
    }
    override fun onBindViewHolder(h: Holder, i: Int) {
        val row = h.itemView.tag as Row; val s = shelves[i]; val moved = row.id != s.id
        row.id = s.id; row.title.text = s.name
        (row.grid.adapter as CardAdapter).set(s.cards)
        if (moved) row.grid.selectedPosition = (places[s.id] ?: 0).coerceIn(0, maxOf(0, s.cards.size - 1))
    }
}

/** A full-screen page. Pages are stacked; Back closes the top one. */
abstract class Screen(val a: MainActivity) {
    val scope: CoroutineScope = MainScope()
    abstract val view: View
    var lastFocus: View? = null
    open fun shown(again: Boolean) {}
    open fun hidden() {}
    open fun closed() {}
    open fun focus() { view.requestFocus() }
    open fun back() = false
    open fun key(e: KeyEvent) = false
    fun end() { closed(); scope.cancel() }

    /** Runs work for this page and hands problems over as plain words. */
    fun task(onError: (String) -> Unit = { a.toast(it) }, work: suspend CoroutineScope.() -> Unit): Job = scope.launch {
        try { work() } catch (e: CancellationException) { throw e } catch (e: ApiError) { onError(e.message!!) } catch (e: Exception) {
            android.util.Log.e("ClassicRed", "Unexpected problem", e); onError("Something went wrong. Try again.")
        }
    }
}

/** Large picture on the right that fades into the background, as on a film's page. */
class Backdrop(context: Context) : FrameLayout(context) {
    private val picture = ImageView(context).apply { scaleType = ImageView.ScaleType.CENTER_CROP }
    init {
        addView(picture, fl(dp(700), dp(394), Gravity.TOP or Gravity.END))
        addView(View(context).apply { background = GradientDrawable(GradientDrawable.Orientation.LEFT_RIGHT, intArrayOf(BG, 0xB0111113.toInt(), 0x22111113)) }, fl(dp(700), dp(395), Gravity.TOP or Gravity.END))
        addView(View(context).apply { background = GradientDrawable(GradientDrawable.Orientation.BOTTOM_TOP, intArrayOf(BG, 0xE0111113.toInt(), 0x00111113)) }, fl(dp(700), dp(260), Gravity.TOP or Gravity.END, t = dp(135)))
        addView(View(context).apply { background = GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM, intArrayOf(0xCC111113.toInt(), 0x00111113)) }, fl(FULL, dp(90)))
    }
    fun show(url: String?) { if (url == null) picture.load(null as String?) else picture.load(url) { crossfade(350) } }
}

/** A list to choose from, over whatever is on screen. */
class Picker(a: MainActivity, title: String, private val options: List<Pair<String, String>>, private val selected: Int = 0, note: String? = null, val pick: (Int) -> Unit) : Screen(a) {
    private var first: View? = null
    override val view = FrameLayout(a).apply {
        setBackgroundColor(0xB3000000.toInt())
        val list = a.column()
        options.forEachIndexed { i, (name, sub) ->
            val row = a.column(a.text(name, 15f, bold = i == selected && options.size > 1, lines = 2)).apply {
                if (sub.isNotEmpty()) addView(a.text(sub, 12f, MUTE, lines = 2), lp(t = dp(4)))
                isFocusable = true; isClickable = true; setPadding(dp(16), dp(11), dp(16), dp(11))
                background = StateListDrawable().apply { addState(intArrayOf(android.R.attr.state_focused), round(RED, dp(6).toFloat())); addState(intArrayOf(), round(0, 0f)) }
                setOnClickListener { a.pop(this@Picker); pick(i) }
            }
            if (i == selected || first == null) first = row
            list.addView(row, lp(FULL, t = dp(2)))
        }
        val panel = a.column(a.text(title, 20f, bold = true, lines = 2)).apply {
            background = round(0xFF1C1C1F.toInt(), dp(10).toFloat()); setPadding(dp(22), dp(22), dp(22), dp(18))
            if (note != null) addView(a.text(note, 13f, MUTE, lines = 6), lp(t = dp(8)))
            addView(ScrollView(a).apply { addView(list); isVerticalScrollBarEnabled = false; isFocusable = false }, lp(FULL, 0, t = dp(12), weight = 1f).also { if (options.size < 6) { it.height = WRAP; it.weight = 0f } })
        }
        addView(panel, fl(dp(460), if (options.size < 6) WRAP else FULL, if (options.size < 6) Gravity.CENTER else Gravity.END).apply { if (options.size >= 6) setMargins(0, dp(20), dp(20), dp(20)) })
    }
    override fun focus() { first?.requestFocus() }
}
