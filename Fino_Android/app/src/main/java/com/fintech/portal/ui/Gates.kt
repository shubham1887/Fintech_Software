package com.fintech.portal.ui

import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.text.format.Formatter
import android.view.View
import android.widget.LinearLayout
import android.widget.TextView
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.lifecycle.lifecycleScope
import com.fintech.portal.BuildConfig
import com.fintech.portal.config.AppConfig
import com.fintech.portal.location.LocationTracker
import com.fintech.portal.update.UpdateManager
import com.google.android.material.progressindicator.LinearProgressIndicator
import kotlinx.coroutines.launch

/**
 * The three things that stop the app from being used, in priority order:
 *
 *  1) Maintenance   — app-config.json "maintenance": true
 *  2) Update        — <portal>/app/version.json announces a newer build (or the legacy
 *                     app-config "minVersionCode"); downloaded and installed in-app
 *  3) Location      — "requireLocation" (default on): permission granted AND location switched on
 *
 * Only ONE blocking dialog is ever on screen. The old version showed a new dialog on every
 * config refresh, so a phone left open during maintenance stacked them up.
 */
class Gates(
    private val activity: AppCompatActivity,
    private val requestLocationPermission: ((Boolean) -> Unit) -> Unit,
    private val onRetry: () -> Unit
) {

    private enum class Kind { NONE, MAINTENANCE, UPDATE, LOCATION }

    private var dialog: AlertDialog? = null
    private var showing = Kind.NONE
    private var updateUi: UpdateUi? = null
    private var downloading = false
    private var lastConfig: AppConfig? = null
    private var postponedVersion = -1

    /** Set once the user has refused the system prompt with "don't ask again". */
    private var locationPermanentlyDenied = false
    private var locationAsked = false

    /**
     * Re-evaluate every gate against the current config and manifest.
     * Returns true while the app is blocked.
     */
    fun evaluate(config: AppConfig): Boolean {
        if (activity.isFinishing || activity.isDestroyed) return true
        lastConfig = config

        if (config.maintenance) {
            show(Kind.MAINTENANCE) { buildMaintenance(config) }
            return true
        }

        val target = updateTarget(config)
            ?.takeUnless { !it.blocking && it.versionCode == postponedVersion }
        if (target != null) {
            if (showing != Kind.UPDATE || updateUi?.target?.versionCode != target.versionCode) {
                show(Kind.UPDATE, force = true) { buildUpdate(target) }
            }
            if (target.blocking) return true
        } else if (showing == Kind.UPDATE && !downloading) {
            dismiss()
        }

        if (config.requireLocation &&
            (!LocationTracker.hasPermission(activity) || !LocationTracker.servicesOn(activity))
        ) {
            if (showing != Kind.UPDATE) show(Kind.LOCATION, force = true) { buildLocation(config) }
            return true
        }

        if (showing == Kind.MAINTENANCE || showing == Kind.LOCATION) dismiss()
        return false
    }

    fun release() = dismiss()

    // ----------------------------------------------------------------- core

    private fun show(kind: Kind, force: Boolean = false, build: () -> AlertDialog) {
        if (showing == kind && dialog?.isShowing == true && !force) return
        dismiss()
        showing = kind
        dialog = build().also { it.show() }
        if (kind == Kind.UPDATE) updateUi?.bindButtons()
    }

    private fun dismiss() {
        runCatching { dialog?.dismiss() }
        dialog = null
        showing = Kind.NONE
        updateUi = null
    }

    // ---------------------------------------------------------- maintenance

    private fun buildMaintenance(config: AppConfig): AlertDialog =
        AlertDialog.Builder(activity)
            .setTitle("Under maintenance")
            .setMessage(config.maintenanceMessage.ifBlank { "We are upgrading the system. Please try again shortly." })
            .setCancelable(false)
            .setPositiveButton("Try again") { _, _ ->
                showing = Kind.NONE
                onRetry()
            }
            .setNegativeButton("Close") { _, _ -> activity.finishAffinity() }
            .create()

    // --------------------------------------------------------------- update

    data class UpdateTarget(
        val versionCode: Int,
        val versionName: String,
        val apkUrl: String,
        val sha256: String,
        val sizeBytes: Long,
        val notes: String,
        val blocking: Boolean,
        /** False for a Play Store / web link: open it rather than download it ourselves. */
        val inApp: Boolean
    )

    private fun updateTarget(config: AppConfig): UpdateTarget? {
        val manifest = UpdateManager.current
        if (manifest != null && manifest.isNewer && manifest.apkUrl.isNotBlank()) {
            return UpdateTarget(
                versionCode = manifest.versionCode,
                versionName = manifest.versionName,
                apkUrl = manifest.apkUrl,
                sha256 = manifest.sha256,
                sizeBytes = manifest.sizeBytes,
                notes = manifest.notes.ifBlank { config.updateMessage },
                // A debug build is a tester's phone: show the update, never lock them out.
                blocking = manifest.isBlocking && !BuildConfig.DEV_TOOLS,
                inApp = true
            )
        }
        // The older switch in app-config.json — still honoured, so a client whose server has
        // no version.json yet can force an update the way it always could.
        if (BuildConfig.VERSION_CODE < config.minVersionCode && config.updateUrl.isNotBlank()) {
            val url = config.updateUrl
            return UpdateTarget(
                versionCode = config.minVersionCode,
                versionName = "",
                apkUrl = url,
                sha256 = "",
                sizeBytes = 0,
                notes = config.updateMessage,
                blocking = config.forceUpdate && !BuildConfig.DEV_TOOLS,
                inApp = url.substringBefore('?').endsWith(".apk", ignoreCase = true)
            )
        }
        return null
    }

    private inner class UpdateUi(val target: UpdateTarget, val status: TextView, val bar: LinearProgressIndicator) {
        fun bindButtons() {
            val d = dialog ?: return
            d.getButton(AlertDialog.BUTTON_POSITIVE)?.setOnClickListener { onUpdatePressed(this) }
            d.getButton(AlertDialog.BUTTON_NEGATIVE)?.setOnClickListener {
                if (target.blocking) {
                    activity.finishAffinity()
                } else {
                    // An optional update is offered once per launch, then the other gates run.
                    postponedVersion = target.versionCode
                    dismiss()
                    lastConfig?.let { evaluate(it) }
                }
            }
            refreshButton()
        }

        fun refreshButton() {
            val button = dialog?.getButton(AlertDialog.BUTTON_POSITIVE) ?: return
            button.isEnabled = !downloading
            button.text = when {
                downloading -> "Downloading…"
                !target.inApp -> "Update"
                UpdateManager.isDownloaded(activity, target.versionCode) -> "Install"
                else -> "Update now"
            }
        }
    }

    private fun buildUpdate(target: UpdateTarget): AlertDialog {
        val pad = (20 * activity.resources.displayMetrics.density).toInt()
        val box = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, pad / 2, pad, 0)
        }
        val from = BuildConfig.VERSION_NAME
        val to = target.versionName.ifBlank { "the latest version" }
        val size = if (target.sizeBytes > 0) " (" + Formatter.formatShortFileSize(activity, target.sizeBytes) + ")" else ""
        val message = TextView(activity).apply {
            text = buildString {
                append("A new version of the app is available. Please update to continue.\n\n")
                append("Installed: ").append(from).append('\n')
                append("Available: ").append(to).append(size)
                if (target.notes.isNotBlank()) append("\n\n").append(target.notes.trim())
            }
            textSize = 14.5f
        }
        val bar = LinearProgressIndicator(activity).apply {
            isIndeterminate = false
            max = 100
            visibility = View.GONE
            setPadding(0, pad / 2, 0, 0)
        }
        val status = TextView(activity).apply {
            textSize = 12.5f
            visibility = View.GONE
            setPadding(0, pad / 4, 0, 0)
        }
        box.addView(message)
        box.addView(bar)
        box.addView(status)

        val dialog = AlertDialog.Builder(activity)
            .setTitle(if (target.blocking) "Update required" else "Update available")
            .setView(box)
            .setCancelable(false)
            // Listeners are attached after show() so a press does not auto-dismiss the dialog.
            .setPositiveButton("Update now", null)
            .setNegativeButton(if (target.blocking) "Close app" else "Later", null)
            .create()
        updateUi = UpdateUi(target, status, bar)
        return dialog
    }

    private fun onUpdatePressed(ui: UpdateUi) {
        val target = ui.target
        if (!target.inApp) {
            runCatching { activity.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(target.apkUrl))) }
            return
        }

        if (UpdateManager.isDownloaded(activity, target.versionCode)) {
            install(ui)
            return
        }

        downloading = true
        ui.refreshButton()
        ui.bar.visibility = View.VISIBLE
        ui.bar.isIndeterminate = true
        ui.status.visibility = View.VISIBLE
        ui.status.text = "Downloading the update…"

        activity.lifecycleScope.launch {
            val error = UpdateManager.download(activity, target.apkUrl, target.versionCode, target.sha256) { pct ->
                if (pct < 0) {
                    ui.bar.isIndeterminate = true
                } else {
                    if (ui.bar.isIndeterminate) ui.bar.isIndeterminate = false
                    ui.bar.setProgressCompat(pct, true)
                    ui.status.text = "Downloading the update… $pct%"
                }
            }
            downloading = false
            if (updateUi !== ui) return@launch
            ui.refreshButton()
            if (error != null) {
                ui.bar.visibility = View.GONE
                ui.status.text = error
                // Last resort: let the phone's browser fetch it.
                ui.status.setOnClickListener {
                    runCatching { activity.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(target.apkUrl))) }
                }
                ui.status.append("\nTap here to download it in the browser instead.")
                return@launch
            }
            ui.bar.isIndeterminate = false
            ui.bar.setProgressCompat(100, true)
            install(ui)
        }
    }

    private fun install(ui: UpdateUi) {
        ui.status.visibility = View.VISIBLE
        when (val result = UpdateManager.install(activity)) {
            UpdateManager.InstallResult.Started ->
                ui.status.text = "Follow Android's prompt to install. The app restarts on the new version."
            UpdateManager.InstallResult.NeedsPermission ->
                ui.status.text = "Allow \"Install unknown apps\" for this app, come back, and press Install."
            is UpdateManager.InstallResult.Failed -> ui.status.text = result.message
        }
        ui.refreshButton()
    }

    // ------------------------------------------------------------- location

    private fun buildLocation(config: AppConfig): AlertDialog {
        val hasPermission = LocationTracker.hasPermission(activity)
        val message = if (!hasPermission) {
            config.brandName + " needs your location to sign you in and to keep your account secure. " +
                "Every transaction is recorded with the place it was made from.\n\n" +
                if (locationPermanentlyDenied) "Location was refused. Open Settings → Permissions → Location and choose \"Allow\"."
                else "Tap Allow and choose \"While using the app\"."
        } else {
            "Your phone's location is switched off. Turn it on to continue using " + config.brandName + "."
        }

        val dialog = AlertDialog.Builder(activity)
            .setTitle("Location required")
            .setMessage(message)
            .setCancelable(false)
            .setPositiveButton(
                when {
                    !hasPermission && locationPermanentlyDenied -> "Open settings"
                    !hasPermission -> "Allow"
                    else -> "Turn on location"
                }, null
            )
            .setNegativeButton("Close app", null)
            .create()

        dialog.setOnShowListener {
            dialog.getButton(AlertDialog.BUTTON_NEGATIVE)?.setOnClickListener { activity.finishAffinity() }
            dialog.getButton(AlertDialog.BUTTON_POSITIVE)?.setOnClickListener {
                when {
                    !LocationTracker.hasPermission(activity) && locationPermanentlyDenied -> openAppSettings()
                    !LocationTracker.hasPermission(activity) -> askPermission(config)
                    else -> runCatching {
                        activity.startActivity(Intent(Settings.ACTION_LOCATION_SOURCE_SETTINGS))
                    }
                }
            }
        }
        return dialog
    }

    private fun askPermission(config: AppConfig) {
        locationAsked = true
        requestLocationPermission { _ ->
            if (!LocationTracker.hasPermission(activity)) {
                // No rationale after a refusal = "don't ask again": only Settings can fix it now.
                val rationale = ActivityCompat.shouldShowRequestPermissionRationale(
                    activity, android.Manifest.permission.ACCESS_FINE_LOCATION
                )
                locationPermanentlyDenied = locationAsked && !rationale
            }
            showing = Kind.NONE
            evaluate(config)
        }
    }

    private fun openAppSettings() {
        runCatching {
            activity.startActivity(
                Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + activity.packageName))
            )
        }
    }
}
