package com.classicred.tv

import org.json.JSONObject

/** Turns what Jellyfin and the plugins send into cards. */
class Library(private val a: MainActivity) {
    companion object { const val FIELDS = "Overview,Genres,ProviderIds,ChildCount"; val TITLES = listOf("Movie", "Series") }

    private fun picture(j: JSONObject, wide: Boolean): String? {
        val id = j.str("Id") ?: return null; val tags = j.optJSONObject("ImageTags")
        val backs = j.optJSONArray("BackdropImageTags").strings(); val parentBacks = j.optJSONArray("ParentBackdropImageTags").strings()
        val primary = tags?.str("Primary")
        if (wide) {
            if (j.str("Type") == "Episode" && primary != null) return Api.image(id, "Primary", primary, 400)
            tags?.str("Thumb")?.let { return Api.image(id, "Thumb", it, 400) }
            if (backs.isNotEmpty()) return Api.image(id, "Backdrop", backs[0], 400)
            if (parentBacks.isNotEmpty()) j.str("ParentBackdropItemId")?.let { return Api.image(it, "Backdrop", parentBacks[0], 400) }
        } else if (j.str("SeriesPrimaryImageTag") != null && j.str("SeriesId") != null) return Api.image(j.str("SeriesId")!!, "Primary", j.str("SeriesPrimaryImageTag"), 260)
        return primary?.let { Api.image(id, "Primary", it, if (wide) 400 else 260) }
    }

    fun backdrop(j: JSONObject): String? {
        j.optJSONArray("BackdropImageTags").strings().firstOrNull()?.let { return Api.image(j.getString("Id"), "Backdrop", it, 1280) }
        val p = j.optJSONArray("ParentBackdropImageTags").strings().firstOrNull()
        return if (p != null && j.str("ParentBackdropItemId") != null) Api.image(j.str("ParentBackdropItemId")!!, "Backdrop", p, 1280) else null
    }

    fun logo(j: JSONObject): String? = j.optJSONObject("ImageTags")?.str("Logo")?.let { Api.image(j.getString("Id"), "Logo", it, 400) }
        ?: j.str("ParentLogoImageTag")?.let { t -> j.str("ParentLogoItemId")?.let { Api.image(it, "Logo", t, 400) } }

    fun facts(j: JSONObject): String {
        val minutes = (j.optLong("RunTimeTicks") / 600000000L).toInt()
        return listOfNotNull(j.int("ProductionYear")?.toString(), j.str("OfficialRating"), if (minutes > 0) length(minutes) else null,
            if (j.isNull("CommunityRating")) null else "★ %.1f".format(j.optDouble("CommunityRating")), j.optJSONArray("Genres").strings().take(3).joinToString(", ").ifEmpty { null }).joinToString("   ·   ")
    }

    fun length(minutes: Int) = if (minutes >= 60) "${minutes / 60} h ${minutes % 60} min" else "$minutes min"
    fun number(j: JSONObject): String { val s = j.int("ParentIndexNumber"); val e = j.int("IndexNumber"); return if (s != null && e != null) "S$s E$e" else if (e != null) "Episode $e" else "" }

    /** @param direct start playing at once, as in "Continue watching". */
    fun card(j: JSONObject, wide: Boolean = false, direct: Boolean = false, inSeries: Boolean = false): Card {
        val type = j.str("Type"); val id = j.getString("Id"); val episode = type == "Episode"
        val done = (j.optJSONObject("UserData")?.optDouble("PlayedPercentage", 0.0) ?: 0.0).toFloat() / 100
        val name = if (episode && !inSeries) j.str("SeriesName") ?: j.str("Name") else j.str("Name")
        val sub = when {
            episode && inSeries -> listOfNotNull(number(j).ifEmpty { null }, if (j.optJSONObject("UserData")?.optBoolean("Played") == true) "Watched" else null).joinToString(" · ")
            episode -> listOf(number(j), j.str("Name") ?: "").filter { it.isNotEmpty() }.joinToString(" · ")
            else -> j.int("ProductionYear")?.toString() ?: ""
        }
        val open = { if (type in listOf("Movie", "Series", "Episode")) a.push(DetailsScreen(a, id)) else if (j.optBoolean("IsFolder")) a.push(GridScreen(a, j.str("Name") ?: "", id)) else a.push(PlayerScreen(a, id)) }
        return Card(id, name ?: "", sub, picture(j, wide), wide, done, backdrop(j), if (episode && inSeries) null else logo(j), j.str("Overview"), facts(j),
            onMenu = if (direct) open else null, open = if (direct) ({ a.push(PlayerScreen(a, id)) }) else ({ open() }))
    }

    /** A title from the For You or Discover plugin. It may or may not be in the library. */
    fun suggestion(j: JSONObject): Card {
        val owned = j.str("LibraryId"); val kind = j.str("Kind") ?: "movie"; val year = j.int("Year")
        val rating = if (j.isNull("Rating")) 0.0 else j.optDouble("Rating", 0.0)
        // For titles in the library the plugin sends addresses on the server itself.
        fun full(s: String?) = s?.let { if (it.startsWith("http")) it else Api.base + "/" + it.trimStart('/') }
        return Card("$kind:${j.str("TmdbId")}", j.str("Name") ?: "", listOfNotNull(year?.toString(), if (owned != null) "In your library" else null).joinToString(" · "), full(j.str("Poster")) ?: owned?.let { Api.image(it, "Primary", null, 260) },
            backdrop = full(j.str("Backdrop")) ?: owned?.let { Api.image(it, "Backdrop", null, 1280) }, logo = full(j.str("Logo")), overview = j.str("Overview"),
            facts = listOfNotNull(year?.toString(), if (kind == "series") "Series" else "Movie", if (rating > 0) "★ %.1f".format(rating) else null).joinToString("   ·   "),
            open = { if (owned != null) a.push(DetailsScreen(a, owned)) else a.push(DiscoverScreen(a, j)) })
    }
}
