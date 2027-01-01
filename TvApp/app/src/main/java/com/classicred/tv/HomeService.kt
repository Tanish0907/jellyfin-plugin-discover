package com.classicred.tv

import android.accessibilityservice.AccessibilityService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.SystemClock
import android.provider.Settings
import android.view.accessibility.AccessibilityEvent

/**
 * Google's TV home screen keeps the Home button for itself, even when another home app is chosen. Someone who wants this app there
 * turns this on in the TV's accessibility settings. When the TV's own home screen opens, this one opens in its place.
 */
class HomeService : AccessibilityService() {
    private var others = emptySet<String>()

    override fun onServiceConnected() {
        val found = packageManager.queryIntentActivities(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME), 0).map { it.activityInfo }
            .filter { it.packageName != packageName && !it.packageName.endsWith(".settings") }
        others = found.map { it.packageName + "/" + (it.targetActivity ?: it.name) }.toSet()
        serviceInfo = serviceInfo.apply { packageNames = found.map { it.packageName }.toTypedArray().ifEmpty { arrayOf(packageName) } }
        // Just after the TV has started, its own home screen is already open.
        if (wanted(this) && SystemClock.elapsedRealtime() < 180_000) show()
    }

    override fun onAccessibilityEvent(e: AccessibilityEvent) {
        if (wanted(this) && "${e.packageName}/${e.className}" in others) show()
    }

    private fun show() { startActivity(Intent(this, MainActivity::class.java).setAction(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION)) }
    override fun onInterrupt() {}

    companion object {
        private fun prefs(c: Context) = c.getSharedPreferences("home", Context.MODE_PRIVATE)
        fun wanted(c: Context) = prefs(c).getBoolean("wanted", false)
        fun want(c: Context, on: Boolean) = prefs(c).edit().putBoolean("wanted", on).apply()
        fun allowed(c: Context) = (Settings.Secure.getString(c.contentResolver, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES) ?: "").split(':')
            .any { ComponentName.unflattenFromString(it) == ComponentName(c, HomeService::class.java) }
    }
}
