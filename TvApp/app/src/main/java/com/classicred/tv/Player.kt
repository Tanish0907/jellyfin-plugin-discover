package com.classicred.tv

import android.media.MediaCodecList
import android.view.Gravity
import android.view.KeyEvent
import android.view.View
import android.widget.FrameLayout
import android.widget.TextView
import androidx.media3.common.text.Cue
import androidx.media3.common.text.CueGroup
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.common.Tracks
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.ui.CaptionStyleCompat
import androidx.media3.ui.PlayerView
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject

/** Tells Jellyfin what this TV can play by itself, so it converts only what it must. */
@UnstableApi
object Abilities {
    private val decoders by lazy { MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.filter { !it.isEncoder } }
    private fun has(mime: String) = decoders.any { d -> d.supportedTypes.any { it.equals(mime, true) } }
    private fun widest(mime: String) = decoders.flatMap { d -> d.supportedTypes.filter { it.equals(mime, true) }.mapNotNull { runCatching { d.getCapabilitiesForType(it).videoCapabilities?.supportedWidths?.upper }.getOrNull() } }.maxOrNull() ?: 1920
    private fun tenBit() = decoders.any { d -> d.supportedTypes.filter { it.equals("video/hevc", true) }.any { t -> runCatching { d.getCapabilitiesForType(t).profileLevels.any { it.profile >= 2 } }.getOrDefault(false) } }

    private fun arr(vararg o: Any) = JSONArray().apply { o.forEach { put(it) } }
    private fun limit(what: String, how: String, value: Any) = json("Condition" to how, "Property" to what, "Value" to value.toString(), "IsRequired" to false)

    fun profile(a: MainActivity): JSONObject {
        val video = listOfNotNull("h264", if (has("video/hevc")) "hevc" else null, if (has("video/x-vnd.on2.vp9")) "vp9" else null, if (has("video/av01")) "av1" else null, if (has("video/mpeg2")) "mpeg2video" else null, if (has("video/mp4v-es")) "mpeg4" else null)
        @Suppress("DEPRECATION") val sink = androidx.media3.exoplayer.audio.AudioCapabilities.getCapabilities(a)
        val audio = mutableListOf("aac", "mp3", "opus", "flac", "vorbis", "pcm_s16le", "pcm_s24le", "alac".takeIf { has("audio/alac") }).filterNotNull() +
            listOfNotNull("ac3".takeIf { has("audio/ac3") || sink.supportsEncoding(C.ENCODING_AC3) }, "eac3".takeIf { has("audio/eac3") || sink.supportsEncoding(C.ENCODING_E_AC3) },
                "dts".takeIf { has("audio/vnd.dts") || sink.supportsEncoding(C.ENCODING_DTS) }, "truehd".takeIf { has("audio/true-hd") || sink.supportsEncoding(C.ENCODING_DOLBY_TRUEHD) })
        @Suppress("DEPRECATION") val hdr = if (android.os.Build.VERSION.SDK_INT >= 24) a.windowManager.defaultDisplay.hdrCapabilities?.supportedHdrTypes?.toList().orEmpty() else emptyList()
        // Without an HDR screen the server turns HDR into normal colours, which looks far better than washed-out HDR.
        val ranges = listOfNotNull("SDR", if (2 in hdr) "HDR10|DOVIWithHDR10" else null, if (4 in hdr) "HDR10Plus" else null, if (3 in hdr) "HLG|DOVIWithHLG" else null, if (1 in hdr && has("video/dolby-vision")) "DOVI" else null).joinToString("|")
        val codecs = JSONArray()
        codecs.put(json("Type" to "Video", "Codec" to "h264", "Conditions" to arr(limit("VideoBitDepth", "LessThanEqual", 8), limit("Width", "LessThanEqual", widest("video/avc")))))
        if ("hevc" in video) codecs.put(json("Type" to "Video", "Codec" to "hevc", "Conditions" to arr(limit("VideoBitDepth", "LessThanEqual", if (tenBit()) 10 else 8), limit("Width", "LessThanEqual", widest("video/hevc")), limit("VideoRangeType", "EqualsAny", ranges))))
        for ((c, m) in listOf("vp9" to "video/x-vnd.on2.vp9", "av1" to "video/av01")) if (c in video) codecs.put(json("Type" to "Video", "Codec" to c, "Conditions" to arr(limit("Width", "LessThanEqual", widest(m)), limit("VideoRangeType", "EqualsAny", ranges))))
        val subs = JSONArray()
        for (f in listOf("vtt", "srt", "subrip", "ass", "ssa", "ttml", "mov_text")) subs.put(json("Format" to if (f == "vtt") "vtt" else f, "Method" to if (f == "vtt") "External" else "Encode"))
        subs.put(json("Format" to "pgssub", "Method" to "Embed")); subs.put(json("Format" to "pgssub", "Method" to "Encode")); subs.put(json("Format" to "dvdsub", "Method" to "Encode"))
        return json("Name" to "Classic Red TV", "MaxStreamingBitrate" to 120_000_000, "MaxStaticBitrate" to 200_000_000,
            "DirectPlayProfiles" to arr(json("Type" to "Video", "Container" to "mp4,m4v,mov,mkv,webm,ts,mpegts,avi", "VideoCodec" to video.joinToString(","), "AudioCodec" to audio.joinToString(","))),
            "TranscodingProfiles" to arr(json("Type" to "Video", "Container" to "ts", "Protocol" to "hls", "Context" to "Streaming", "VideoCodec" to "h264", "AudioCodec" to "aac,mp3" + (if ("ac3" in audio) ",ac3" else ""), "MaxAudioChannels" to "6", "MinSegments" to 1, "BreakOnNonKeyFrames" to false)),
            "CodecProfiles" to codecs, "SubtitleProfiles" to subs)
    }
}

@UnstableApi
class PlayerScreen(a: MainActivity, private var id: String, private val fromStart: Boolean = false, private val called: String? = null) : Screen(a) {
    private val http = DefaultHttpDataSource.Factory().setConnectTimeoutMs(15000).setReadTimeoutMs(60000).setDefaultRequestProperties(mapOf("Authorization" to Api.authorization()))
    private val player = ExoPlayer.Builder(a, DefaultRenderersFactory(a).setEnableDecoderFallback(true)).setMediaSourceFactory(DefaultMediaSourceFactory(DefaultDataSource.Factory(a, http)))
        .setAudioAttributes(androidx.media3.common.AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MOVIE).build(), true).build()
    private var item = JSONObject()
    private var source = JSONObject()
    private var session = ""
    private var method = "DirectPlay"
    private var audio: Int? = null
    private var subtitle: Int? = null
    private var next: JSONObject? = null
    private var started = false
    private var convert = false
    private var wasPlaying = true
    private var reports: Job? = null
    private var loading: Job? = null

    private val title = a.text("", 24f, bold = true)
    private val sub = a.text("", 14f, MUTE)
    private val time = a.text("", 13f); private val remain = a.text("", 13f)
    private val done = View(a).apply { setBackgroundColor(RED) }; private val ahead = View(a).apply { setBackgroundColor(0x66FFFFFF) }
    private val track = FrameLayout(a).apply { setBackgroundColor(0x40FFFFFF); addView(ahead, fl(0, FULL)); addView(done, fl(0, FULL)) }
    private val wait = a.spinner()
    private val problem = a.column().apply { gravity = Gravity.CENTER; visibility = View.GONE }
    private val pause = a.button("❚❚  Pause") { toggle() }
    private val nextButton = a.button("Next episode") { next?.let { go(it) } }
    private val buttons = a.line(pause, a.button("Captions") { subtitles() }, a.button("Audio") { sounds() }, a.button("From the start") { player.seekTo(0); player.play(); wake() }, nextButton).apply {
        for (i in 0 until childCount) getChildAt(i).layoutParams = lp(r = a.dp(10)); nextButton.visibility = View.GONE
    }
    private val controls = FrameLayout(a).apply {
        background = android.graphics.drawable.GradientDrawable(android.graphics.drawable.GradientDrawable.Orientation.TOP_BOTTOM, intArrayOf(0xB3000000.toInt(), 0x00000000, 0x00000000, 0xE6000000.toInt()))
        addView(a.column(title, sub).apply { title.layoutParams = lp(FULL); sub.layoutParams = lp(FULL, t = dp(5)) }, fl(FULL, l = dp(EDGE), r = dp(EDGE), t = dp(30)))
        addView(a.column(a.line(time, track, remain).apply { time.layoutParams = lp(dp(64)); track.layoutParams = lp(0, dp(5), weight = 1f); remain.layoutParams = lp(dp(72)); remain.gravity = Gravity.END }, buttons).apply { buttons.layoutParams = lp(t = dp(18)); getChildAt(0).layoutParams = lp(FULL) },
            fl(FULL, WRAP, Gravity.BOTTOM, l = dp(EDGE), r = dp(EDGE), b = dp(30)))
    }
    private val screen = PlayerView(a).apply {
        useController = false; isFocusable = false; player = this@PlayerScreen.player; setShowBuffering(PlayerView.SHOW_BUFFERING_NEVER); setShutterBackgroundColor(0xFF000000.toInt())
        subtitleView?.setStyle(CaptionStyleCompat(0xFFFFFFFF.toInt(), 0, 0, CaptionStyleCompat.EDGE_TYPE_OUTLINE, 0xFF000000.toInt(), null)); subtitleView?.setApplyEmbeddedStyles(false); subtitleView?.setBottomPaddingFraction(.07f)
    }
    override val view = FrameLayout(a).apply {
        setBackgroundColor(0xFF000000.toInt()); isFocusable = true
        if (android.os.Build.VERSION.SDK_INT >= 26) defaultFocusHighlightEnabled = false
        addView(this@PlayerScreen.screen, fl(FULL, FULL)); addView(controls, fl(FULL, FULL)); addView(wait, fl(dp(56), dp(56), Gravity.CENTER)); addView(problem, fl(FULL, FULL, Gravity.CENTER))
    }

    init {
        player.addListener(object : Player.Listener {
            override fun onPlaybackStateChanged(s: Int) {
                wait.visibility = if (s == Player.STATE_BUFFERING) View.VISIBLE else View.GONE
                if (s == Player.STATE_READY && !started) begin()
                if (s == Player.STATE_ENDED) { val n = next; if (n != null) go(n) else a.pop(this@PlayerScreen) }
            }
            override fun onIsPlayingChanged(on: Boolean) { screen.keepScreenOn = on || player.playWhenReady; pause.text = if (player.playWhenReady) "❚❚  Pause" else "▶  Play"; if (started) report("/Progress") }
            override fun onTracksChanged(t: Tracks) { choose(t) }
            // Web captions say where on the screen they go. Those at the bottom have to follow lift() instead, or they'd cover the buttons.
            override fun onCues(g: CueGroup) {
                screen.subtitleView?.setCues(g.cues.map { c ->
                    val low = c.bitmap == null && c.line != Cue.DIMEN_UNSET && (if (c.lineType == Cue.LINE_TYPE_NUMBER) c.line < 0 else c.line >= .5f)
                    if (low) c.buildUpon().setLine(Cue.DIMEN_UNSET, Cue.TYPE_UNSET).setLineAnchor(Cue.TYPE_UNSET).build() else c
                })
            }
            override fun onPlayerError(e: PlaybackException) {
                android.util.Log.w("ClassicRed", "Playback problem, method $method", e)
                val at = player.currentPosition
                // The TV couldn't play the file itself: let the server convert it.
                if (!convert && method == "DirectPlay") { convert = true; prepare(at) }
                else fail(if (e.errorCode in 2000..2999) "The video stopped arriving. Check Jellyfin and the network." else "This TV can't play this video.", at)
            }
        })
    }

    override fun shown(again: Boolean) { if (!again) load(id) else { wake(); if (wasPlaying) player.play() } }
    override fun hidden() { wasPlaying = player.playWhenReady; player.pause() }
    override fun closed() { stopped(); player.release() }
    override fun focus() { view.requestFocus() }

    private fun load(item0: String) {
        id = item0; next = null; audio = null; subtitle = null; convert = false; nextButton.visibility = View.GONE; wait.visibility = View.VISIBLE; problem.visibility = View.GONE
        loading?.cancel()
        loading = task({ fail(it, 0) }) {
            item = Api.get("/Items/$id", "userId" to Api.userId)
            if (item.str("Type") == "Episode") { title.text = item.str("SeriesName"); sub.text = listOf(Library(a).number(item), item.str("Name") ?: "").filter { it.isNotEmpty() }.joinToString(" · ") } else { title.text = called ?: item.str("Name"); sub.text = item.int("ProductionYear")?.toString() ?: "" }
            wake()
            open(if (fromStart && !started) 0 else (item.optJSONObject("UserData")?.optLong("PlaybackPositionTicks") ?: 0) / 10000, true)
            item.str("SeriesId")?.let { show -> runCatching { next = Api.get("/Shows/$show/Episodes", "userId" to Api.userId, "startItemId" to id, "limit" to 2).list("Items").getOrNull(1)?.takeIf { it.str("LocationType") != "Virtual" }; nextButton.visibility = if (next != null) View.VISIBLE else View.GONE } }
        }
    }

    private fun prepare(at: Long) { wait.visibility = View.VISIBLE; problem.visibility = View.GONE; loading?.cancel(); loading = task({ fail(it, at) }) { open(at, false) } }

    private suspend fun open(at: Long, first: Boolean) {
        val old = session.takeIf { method == "Transcode" }
        val body = json("UserId" to Api.userId, "DeviceProfile" to Abilities.profile(a), "MaxStreamingBitrate" to 120_000_000, "StartTimeTicks" to at * 10000, "AutoOpenLiveStream" to true,
            "EnableDirectPlay" to !convert, "EnableDirectStream" to true, "EnableTranscoding" to true, "AllowVideoStreamCopy" to !convert, "AllowAudioStreamCopy" to true)
        audio?.let { body.put("AudioStreamIndex", it) }; subtitle?.let { body.put("SubtitleStreamIndex", it) }
        if (!first) source.str("Id")?.let { body.put("MediaSourceId", it) }
        val r = Api.post("/Items/$id/PlaybackInfo", body, "userId" to Api.userId)
        source = r.list("MediaSources").firstOrNull() ?: throw ApiError(0, "Jellyfin has no playable version of this.")
        session = r.str("PlaySessionId") ?: ""
        if (old != null) App.background.launch { stopConverting(old) }
        if (audio == null) audio = source.int("DefaultAudioStreamIndex")
        if (subtitle == null) subtitle = source.int("DefaultSubtitleStreamIndex") ?: -1
        val url = if (source.optBoolean("SupportsDirectPlay") && !convert) { method = "DirectPlay"; "${Api.base}/Videos/$id/stream?static=true&mediaSourceId=${source.str("Id")}&playSessionId=$session" + (source.str("LiveStreamId")?.let { "&liveStreamId=$it" } ?: "") }
            else { method = "Transcode"; Api.base + (source.str("TranscodingUrl") ?: throw ApiError(0, "Jellyfin can't convert this video for the TV.")) }
        val subs = source.list("MediaStreams").filter { it.str("Type") == "Subtitle" && it.str("DeliveryMethod") == "External" && it.str("DeliveryUrl") != null }.map {
            MediaItem.SubtitleConfiguration.Builder(android.net.Uri.parse(Api.base + it.str("DeliveryUrl"))).setMimeType(MimeTypes.TEXT_VTT).setId("sub${it.optInt("Index")}").setLanguage(it.str("Language")).setLabel(it.str("DisplayTitle")).build()
        }
        val media = MediaItem.Builder().setUri(url).setSubtitleConfigurations(subs).apply { if (method == "Transcode") setMimeType(MimeTypes.APPLICATION_M3U8) }.build()
        player.setMediaItem(media, at); player.prepare(); player.play()
    }

    /** Turns on the sound and captions that were asked for. */
    private fun choose(t: Tracks) {
        val p = player.trackSelectionParameters.buildUpon().clearOverrides()
        val streams = source.list("MediaStreams")
        if (method == "DirectPlay") {
            val nth = streams.filter { it.str("Type") == "Audio" && !it.optBoolean("IsExternal") }.indexOfFirst { it.optInt("Index") == audio }
            t.groups.filter { it.type == C.TRACK_TYPE_AUDIO }.getOrNull(nth)?.let { p.addOverride(TrackSelectionOverride(it.mediaTrackGroup, 0)) }
        }
        val want = streams.firstOrNull { it.optInt("Index") == subtitle && it.str("Type") == "Subtitle" }
        fun side(f: Format) = f.id?.substringAfterLast(':')?.startsWith("sub") == true
        val texts = t.groups.filter { it.type == C.TRACK_TYPE_TEXT }
        val group = when (want?.str("DeliveryMethod")) {
            "External" -> texts.firstOrNull { it.getTrackFormat(0).id?.substringAfterLast(':') == "sub$subtitle" }
            "Embed" -> texts.filter { !side(it.getTrackFormat(0)) }.getOrNull(streams.filter { it.str("Type") == "Subtitle" && !it.optBoolean("IsExternal") }.indexOfFirst { it.optInt("Index") == subtitle })
            else -> null
        }
        p.setTrackTypeDisabled(C.TRACK_TYPE_TEXT, group == null)
        if (group != null) p.addOverride(TrackSelectionOverride(group.mediaTrackGroup, 0))
        val new = p.build(); if (new != player.trackSelectionParameters) player.trackSelectionParameters = new
    }

    private fun subtitles() {
        val list = source.list("MediaStreams").filter { it.str("Type") == "Subtitle" }
        val names = listOf("Off" to "") + list.map { (it.str("DisplayTitle") ?: it.str("Language") ?: "Captions") to "" }
        val find = Api.canCaption && item.str("Type") in listOf("Movie", "Episode")
        val now = list.indexOfFirst { it.optInt("Index") == subtitle } + 1
        a.push(Picker(a, "Captions", if (find) names + ("Find more online…" to "") else names, now) {
            if (it == names.size) return@Picker find()
            val had = list.getOrNull(now - 1); val new = list.getOrNull(it - 1); subtitle = new?.optInt("Index") ?: -1
            // Picture-based captions are drawn into the video by the server, so those need a fresh start.
            if (had?.str("DeliveryMethod") == "Encode" || new?.str("DeliveryMethod") == "Encode") prepare(player.currentPosition) else { choose(player.currentTracks); report("/Progress") }
        })
    }

    private fun find() = Captions(this, id) {
        task { val at = player.currentPosition; val before = source.list("MediaStreams").filter { it.str("Type") == "Subtitle" }.mapNotNull { it.str("Path") }.toSet()
            val fresh = Api.get("/Items/$id", "userId" to Api.userId).list("MediaStreams").filter { it.str("Type") == "Subtitle" }
            // New files go to the front of the list, which moves the numbers of everything after them.
            val sound = source.list("MediaStreams").filter { it.str("Type") == "Audio" }.indexOfFirst { it.optInt("Index") == audio }
            val all = Api.get("/Items/$id", "userId" to Api.userId).list("MediaStreams").filter { it.str("Type") == "Audio" }
            audio = all.getOrNull(sound)?.int("Index"); (fresh.firstOrNull { it.str("Path") != null && it.str("Path") !in before } ?: fresh.firstOrNull { it.optBoolean("IsExternal") })?.let { subtitle = it.int("Index") }
            open(at, true) }
    }.choose()

    private fun sounds() {
        val list = source.list("MediaStreams").filter { it.str("Type") == "Audio" }
        if (list.isEmpty()) return a.toast("This video has no sound.")
        a.push(Picker(a, "Audio", list.map { (it.str("DisplayTitle") ?: it.str("Language") ?: "Audio") to "" }, list.indexOfFirst { it.optInt("Index") == audio }.coerceAtLeast(0)) {
            val new = list[it].optInt("Index"); if (new != audio) { audio = new; prepare(player.currentPosition) }
        })
    }

    private fun go(n: JSONObject) { stopped(); player.stop(); player.clearMediaItems(); load(n.getString("Id")) }

    private fun fail(why: String, at: Long) {
        player.stop(); wait.visibility = View.GONE; sleep(); problem.removeAllViews()
        problem.addView(a.text(why, 18f, bold = true, lines = 3)); problem.addView(a.line(a.button("Try again", primary = true) { prepare(at); view.requestFocus() }, a.button("Back") { a.pop(this) }).apply { getChildAt(1).layoutParams = lp(l = a.dp(10)) }, lp(t = a.dp(18)))
        problem.visibility = View.VISIBLE; problem.requestFocus()
    }

    // ---- What Jellyfin is told, so "Continue watching" is right everywhere ----
    private fun state() = json("ItemId" to id, "MediaSourceId" to source.str("Id"), "PlaySessionId" to session, "PositionTicks" to player.currentPosition.coerceAtLeast(0) * 10000, "IsPaused" to !player.playWhenReady,
        "CanSeek" to true, "PlayMethod" to method, "AudioStreamIndex" to audio, "SubtitleStreamIndex" to subtitle, "LiveStreamId" to source.str("LiveStreamId"))
    private fun report(path: String) { val s = state(); App.background.launch { runCatching { Api.post("/Sessions/Playing$path", s) } } }
    private fun begin() { started = true; report(""); reports?.cancel(); reports = scope.launch { while (true) { delay(10000); report("/Progress") } } }
    private fun stopped() {
        reports?.cancel(); if (!started) return
        started = false; val s = state(); val converting = session.takeIf { method == "Transcode" }
        App.background.launch { runCatching { Api.post("/Sessions/Playing/Stopped", s) }; if (converting != null) stopConverting(converting) }
    }
    private suspend fun stopConverting(session: String) { runCatching { Api.call("DELETE", "/Videos/ActiveEncodings", mapOf("deviceId" to Api.device, "playSessionId" to session)) } }

    // ---- Controls ----
    private val sleeper = Runnable { if (player.isPlaying) sleep() else wakeLater() }
    private fun wakeLater() { view.removeCallbacks(sleeper); view.postDelayed(sleeper, 4500) }
    // Captions move up while the controls are in their place.
    private fun lift(up: Boolean) { screen.subtitleView?.setBottomPaddingFraction(if (up) .27f else .07f) }
    private fun sleep() { controls.visibility = View.GONE; lift(false); if (problem.visibility != View.VISIBLE) view.requestFocus() }
    private fun wake() { controls.visibility = View.VISIBLE; lift(true); tick(); wakeLater() }
    private val ticker = object : Runnable { override fun run() { if (controls.visibility == View.VISIBLE) tick() } }
    private fun clock(ms: Long): String { val s = ms / 1000; return if (s >= 3600) "%d:%02d:%02d".format(s / 3600, s / 60 % 60, s % 60) else "%d:%02d".format(s / 60, s % 60) }
    private fun tick() {
        val long = length(); val at = jump ?: player.currentPosition
        time.text = clock(at); remain.text = if (long > 0) "-" + clock((long - at).coerceAtLeast(0)) else ""
        if (long > 0) { done.layoutParams = fl((track.width * at / long).toInt(), FULL); ahead.layoutParams = fl((track.width * player.bufferedPosition / long).toInt().coerceAtMost(track.width), FULL) }
        view.removeCallbacks(ticker); view.postDelayed(ticker, 500)
    }
    private fun length() = player.duration.takeIf { it > 0 } ?: (source.optLong("RunTimeTicks") / 10000)
    private fun toggle() { if (player.playWhenReady) player.pause() else player.play(); wake() }

    // Presses add up, so holding the key moves quickly and the video only jumps once.
    private var jump: Long? = null
    private val land = Runnable { jump?.let { player.seekTo(it); jump = null; wakeLater() } }
    private fun move(by: Long, held: Int) {
        val step = by * when { held > 30 -> 12; held > 10 -> 4; else -> 1 }
        jump = ((jump ?: player.currentPosition) + step).coerceIn(0, (length() - 3000).coerceAtLeast(0)); wake()
        view.removeCallbacks(land); view.postDelayed(land, 450)
    }

    override fun back(): Boolean { if (controls.visibility == View.VISIBLE && player.isPlaying) { sleep(); return true }; return false }

    override fun key(e: KeyEvent): Boolean {
        if (problem.visibility == View.VISIBLE) return false
        val down = e.action == KeyEvent.ACTION_DOWN; val onButtons = buttons.hasFocus()
        when (e.keyCode) {
            KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_DPAD_RIGHT -> { if (onButtons) { if (down) wakeLater(); return false }; if (down) move(if (e.keyCode == KeyEvent.KEYCODE_DPAD_LEFT) -10000 else 10000, e.repeatCount); return true }
            KeyEvent.KEYCODE_MEDIA_REWIND -> { if (down) move(-10000, e.repeatCount); return true }
            KeyEvent.KEYCODE_MEDIA_FAST_FORWARD -> { if (down) move(10000, e.repeatCount); return true }
            KeyEvent.KEYCODE_DPAD_CENTER, KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> { if (onButtons) { if (down) wakeLater(); return false }; if (down && e.repeatCount == 0) toggle(); return true }
            KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyEvent.KEYCODE_SPACE -> { if (down && e.repeatCount == 0) toggle(); return true }
            KeyEvent.KEYCODE_MEDIA_PLAY -> { if (down) { player.play(); wake() }; return true }
            KeyEvent.KEYCODE_MEDIA_PAUSE -> { if (down) { player.pause(); wake() }; return true }
            KeyEvent.KEYCODE_MEDIA_STOP -> { if (down) a.pop(this); return true }
            KeyEvent.KEYCODE_MEDIA_NEXT -> { if (down) next?.let { go(it) }; return true }
            KeyEvent.KEYCODE_DPAD_DOWN -> { if (down) { wake(); if (!onButtons) pause.requestFocus() }; return true }
            KeyEvent.KEYCODE_DPAD_UP -> { if (down) { wake(); if (onButtons) view.requestFocus() }; return true }
        }
        return false
    }
}
