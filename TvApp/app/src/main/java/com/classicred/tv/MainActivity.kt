package com.classicred.tv

import android.content.ComponentName
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.view.KeyEvent
import android.view.View
import android.widget.FrameLayout
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.OnBackPressedCallback

class MainActivity : ComponentActivity() {
    private lateinit var root: FrameLayout
    private val stack = ArrayList<Screen>()
    private var away = false
    val home get() = stack[0] as HomeScreen

    override fun onCreate(saved: Bundle?) {
        super.onCreate(saved)
        root = FrameLayout(this); setContentView(root)
        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) { override fun handleOnBackPressed() = goBack() })
        push(HomeScreen(this))
        if (!Api.signedIn) push(SignInScreen(this))
    }

    fun toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_LONG).show()

    fun push(s: Screen) {
        stack.lastOrNull()?.let { old ->
            old.lastFocus = old.view.findFocus(); old.hidden()
            if (s is Picker) { (old.view as? android.view.ViewGroup)?.descendantFocusability = android.view.ViewGroup.FOCUS_BLOCK_DESCENDANTS } else old.view.visibility = View.GONE
        }
        stack.add(s); root.addView(s.view, FrameLayout.LayoutParams(FULL, FULL)); s.shown(false); s.focus()
    }

    fun pop(s: Screen = stack.last()) {
        if (stack.size < 2 || s !in stack || s is HomeScreen) return
        val top = s === stack.last(); stack.remove(s); s.end(); root.removeView(s.view)
        if (top) stack.last().let { now ->
            (now.view as? android.view.ViewGroup)?.descendantFocusability = android.view.ViewGroup.FOCUS_AFTER_DESCENDANTS
            now.view.visibility = View.VISIBLE; now.shown(true)
            if (now.lastFocus?.isAttachedToWindow != true || now.lastFocus?.requestFocus() != true) now.focus()
        }
    }

    /** Opens a page in place of the current one. */
    fun swap(s: Screen) { val old = stack.last(); push(s); stack.remove(old); old.end(); root.removeView(old.view) }

    fun toHome() { while (stack.size > 1) pop() }

    private fun goBack() {
        val top = stack.last()
        if (top.back()) return
        if (stack.size > 1) pop() else if (!isHome()) moveTaskToBack(true)
    }

    override fun dispatchKeyEvent(e: KeyEvent) = stack.last().key(e) || super.dispatchKeyEvent(e)

    override fun onNewIntent(i: Intent) {
        super.onNewIntent(i)
        // The remote's Home button, when this app is the home screen.
        if (i.hasCategory(Intent.CATEGORY_HOME) && !away && Api.signedIn) { toHome(); home.toTop() }
    }

    override fun onStart() { super.onStart(); if (away) { away = false; stack.last().shown(true) } }
    override fun onStop() { super.onStop(); away = true; stack.last().hidden() }
    override fun onDestroy() { super.onDestroy(); stack.forEach { it.end() } }

    // ---- Home screen of the TV ----
    private val alias by lazy { ComponentName(this, "com.classicred.tv.Launcher") }
    /** Both ways of being the home screen: chosen as the home app, or through the accessibility setting. */
    fun offeredAsHome() = packageManager.getComponentEnabledSetting(alias) == PackageManager.COMPONENT_ENABLED_STATE_ENABLED
    fun offerAsHome(on: Boolean) { HomeService.want(this, on); packageManager.setComponentEnabledSetting(alias, if (on) PackageManager.COMPONENT_ENABLED_STATE_ENABLED else PackageManager.COMPONENT_ENABLED_STATE_DEFAULT, PackageManager.DONT_KILL_APP) }
    fun isHome() = offeredAsHome() && (HomeService.allowed(this) || chosenAsHome())
    private fun chosenAsHome() = packageManager.resolveActivity(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME), PackageManager.MATCH_DEFAULT_ONLY)?.activityInfo?.packageName == packageName
    fun open(vararg intents: Intent): Boolean {
        for (i in intents) try { startActivity(i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or if (i.action?.startsWith("android.settings") == true) Intent.FLAG_ACTIVITY_CLEAR_TASK else 0)); return true } catch (_: Exception) { /* not on this TV, try the next */ }
        return false
    }
}
