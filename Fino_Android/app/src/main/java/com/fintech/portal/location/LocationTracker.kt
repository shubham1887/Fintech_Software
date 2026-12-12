package com.fintech.portal.location

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.location.Location
import android.location.LocationManager
import android.os.Build
import android.os.CancellationSignal
import android.os.Handler
import android.os.Looper
import androidx.core.content.ContextCompat
import androidx.core.location.LocationManagerCompat
import org.json.JSONObject
import java.util.Locale
import java.util.concurrent.atomic.AtomicBoolean

/**
 * The phone's position, for the sign-in guard and the signed-in location trail.
 *
 * Plain [LocationManager] on purpose — no Play Services dependency, so it behaves the same on
 * every phone a retail counter might own. Foreground only: the app asks for a fix while it is
 * open (on launch, on resume and every few minutes), never in the background, which keeps it
 * clear of the background-location permission and its battery cost.
 */
object LocationTracker {

    data class Fix(
        val latitude: Double,
        val longitude: Double,
        val accuracy: Float,
        val time: Long,
        val provider: String,
        val mock: Boolean
    )

    /** Why there is no fix — the page shows a specific fix-it message for each. */
    enum class Status(val wire: String) {
        OK("ok"), DENIED("denied"), OFF("off"), UNAVAILABLE("unavailable")
    }

    @Volatile
    var last: Fix? = null
        private set

    fun hasPermission(context: Context): Boolean =
        granted(context, Manifest.permission.ACCESS_FINE_LOCATION) ||
            granted(context, Manifest.permission.ACCESS_COARSE_LOCATION)

    private fun granted(context: Context, permission: String) =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    fun servicesOn(context: Context): Boolean {
        val lm = manager(context) ?: return false
        return LocationManagerCompat.isLocationEnabled(lm)
    }

    fun status(context: Context): Status = when {
        !hasPermission(context) -> Status.DENIED
        !servicesOn(context) -> Status.OFF
        last == null -> Status.UNAVAILABLE
        else -> Status.OK
    }

    private fun manager(context: Context): LocationManager? =
        ContextCompat.getSystemService(context, LocationManager::class.java)

    /** The freshest fix any provider already holds — instant, may be old or missing. */
    @SuppressLint("MissingPermission")
    fun lastKnown(context: Context): Fix? {
        if (!hasPermission(context)) return null
        val lm = manager(context) ?: return null
        val best = runCatching { lm.getProviders(true) }.getOrDefault(emptyList())
            .mapNotNull { runCatching { lm.getLastKnownLocation(it) }.getOrNull() }
            .maxByOrNull { it.time }
            ?: return last
        return remember(best)
    }

    /**
     * Ask for a current fix, answering on the main thread within [timeoutMs]. Falls back to the
     * last known position (so a weak GPS indoors still yields the network fix it had a minute
     * ago) and finally to null.
     */
    @SuppressLint("MissingPermission")
    fun requestFresh(context: Context, timeoutMs: Long = 15_000L, callback: (Fix?) -> Unit) {
        val app = context.applicationContext
        val main = Handler(Looper.getMainLooper())
        if (!hasPermission(app) || !servicesOn(app)) {
            main.post { callback(null) }
            return
        }
        val lm = manager(app)
        if (lm == null) {
            main.post { callback(null) }
            return
        }

        val provider = pickProvider(lm)
        if (provider == null) {
            main.post { callback(lastKnown(app)) }
            return
        }

        val answered = AtomicBoolean(false)
        val signal = CancellationSignal()
        val timeout = Runnable {
            if (answered.compareAndSet(false, true)) {
                signal.cancel()
                callback(lastKnown(app))
            }
        }
        main.postDelayed(timeout, timeoutMs)

        try {
            LocationManagerCompat.getCurrentLocation(
                lm, provider, signal, ContextCompat.getMainExecutor(app)
            ) { location: Location? ->
                if (answered.compareAndSet(false, true)) {
                    main.removeCallbacks(timeout)
                    callback(if (location != null) remember(location) else lastKnown(app))
                }
            }
        } catch (t: Throwable) {
            if (answered.compareAndSet(false, true)) {
                main.removeCallbacks(timeout)
                callback(lastKnown(app))
            }
        }
    }

    /** Fused when the phone has it (Android 12+), otherwise network (fast, indoors), then GPS. */
    private fun pickProvider(lm: LocationManager): String? {
        val enabled = runCatching { lm.getProviders(true) }.getOrDefault(emptyList())
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && enabled.contains(LocationManager.FUSED_PROVIDER)) {
            return LocationManager.FUSED_PROVIDER
        }
        return when {
            enabled.contains(LocationManager.NETWORK_PROVIDER) -> LocationManager.NETWORK_PROVIDER
            enabled.contains(LocationManager.GPS_PROVIDER) -> LocationManager.GPS_PROVIDER
            else -> enabled.firstOrNull { it != LocationManager.PASSIVE_PROVIDER }
        }
    }

    @Suppress("DEPRECATION")
    private fun remember(location: Location): Fix {
        val mock = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) location.isMock
        else location.isFromMockProvider
        val fix = Fix(
            latitude = location.latitude,
            longitude = location.longitude,
            accuracy = if (location.hasAccuracy()) location.accuracy else 0f,
            time = location.time,
            provider = location.provider.orEmpty(),
            mock = mock
        )
        val previous = last
        if (previous == null || fix.time >= previous.time) last = fix
        return fix
    }

    /** What the page receives — `NativeApp.location()` and the `native:location` event. */
    fun toJson(context: Context, fix: Fix? = last): JSONObject {
        val status = when {
            !hasPermission(context) -> Status.DENIED
            !servicesOn(context) -> Status.OFF
            fix == null -> Status.UNAVAILABLE
            else -> Status.OK
        }
        val json = JSONObject().put("status", status.wire).put("ok", status == Status.OK && fix != null)
        if (fix != null) {
            json.put("latitude", String.format(Locale.US, "%.6f", fix.latitude))
                .put("longitude", String.format(Locale.US, "%.6f", fix.longitude))
                .put("accuracy", fix.accuracy.toDouble())
                .put("time", fix.time)
                .put("provider", fix.provider)
                .put("mock", fix.mock)
        }
        return json
    }
}
