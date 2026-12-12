package com.fintech.portal.update

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.util.Log
import androidx.core.content.FileProvider
import com.fintech.portal.BuildConfig
import com.fintech.portal.config.AppConfig
import com.fintech.portal.util.Net
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest

/**
 * In-app self-update for an APK that is handed out from the client's own portal.
 *
 * The release publishes `<portal>/app/version.json` next to the APK (deploy/lib/Branding.ps1
 * reads the versionCode straight out of the APK it publishes, so nobody types a number):
 *
 *   { "versionCode": 7, "versionName": "1.0.6", "apk": "/app/finocore.apk",
 *     "sha256": "…", "size": 6123456, "mandatory": true, "notes": "…" }
 *
 * Any install whose versionCode is lower is stopped by [com.fintech.portal.ui.Gates] and
 * updated from inside the app: download → checksum → same package / same signing key →
 * Android's own installer. Nothing here can install an APK the OS would not already accept;
 * the checks exist so that a bad download fails with a clear message instead of the
 * installer's "App not installed".
 */
object UpdateManager {

    private const val TAG = "UpdateManager"
    private const val PREFS = "portal_update"
    private const val KEY_JSON = "manifest_json"
    private const val KEY_FETCHED_AT = "manifest_fetched_at"
    private const val UPDATE_DIR = "updates"
    private const val UPDATE_FILE = "update.apk"

    data class Manifest(
        val versionCode: Int,
        val versionName: String,
        val apkUrl: String,
        val sha256: String,
        val sizeBytes: Long,
        val mandatory: Boolean,
        val notes: String,
        val minSupportedVersionCode: Int
    ) {
        /** Newer than what is running? */
        val isNewer: Boolean get() = versionCode > BuildConfig.VERSION_CODE

        /**
         * Must the user update before using the app? By default yes — the whole point of the
         * manifest is that everyone moves to the published build. A release can mark itself
         * optional ("mandatory": false), but never below minSupportedVersionCode.
         */
        val isBlocking: Boolean
            get() = isNewer && (mandatory || BuildConfig.VERSION_CODE < minSupportedVersionCode)
    }

    sealed class InstallResult {
        object Started : InstallResult()
        object NeedsPermission : InstallResult()
        data class Failed(val message: String) : InstallResult()
    }

    private lateinit var prefs: SharedPreferences

    @Volatile
    var current: Manifest? = null
        private set

    /** A verified download, so a second press (e.g. after granting install permission) does not re-download. */
    @Volatile
    private var verifiedFor: Int = -1

    fun init(context: Context) {
        prefs = context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        current = prefs.getString(KEY_JSON, null)?.let { parse(it) }
        // A manifest cached from before an update describes the build that is now running.
        if (current?.isNewer == false) cleanup(context)
    }

    val lastFetchedAt: Long get() = if (::prefs.isInitialized) prefs.getLong(KEY_FETCHED_AT, 0L) else 0L

    /** Fetch the manifest. On failure the previous one stays in force. */
    suspend fun refresh(config: AppConfig): Manifest? = withContext(Dispatchers.IO) {
        val base = config.versionManifestUrl()
        if (base.isBlank()) return@withContext current
        // Cache-buster: an IIS / CDN cache in front of a static JSON must not hide a release.
        val url = base + (if (base.contains('?')) "&" else "?") + "t=" + System.currentTimeMillis()
        val body = Net.get(url) ?: return@withContext current
        val parsed = parse(body, config) ?: return@withContext current
        prefs.edit()
            .putString(KEY_JSON, body)
            .putLong(KEY_FETCHED_AT, System.currentTimeMillis())
            .apply()
        current = parsed
        parsed
    }

    private fun parse(body: String, config: AppConfig? = null): Manifest? = runCatching {
        val json = JSONObject(body)
        val code = json.optInt("versionCode", 0)
        if (code <= 0) return@runCatching null
        val apk = json.optString("apk", "").ifBlank { json.optString("apkUrl", "") }
        val resolved = when {
            apk.isBlank() -> ""
            apk.startsWith("http", ignoreCase = true) -> apk
            config != null -> config.resolveAgainstManifest(apk)
            else -> apk
        }
        Manifest(
            versionCode = code,
            versionName = json.optString("versionName", ""),
            apkUrl = resolved,
            sha256 = json.optString("sha256", "").trim().lowercase(),
            sizeBytes = json.optLong("size", 0L),
            mandatory = json.optBoolean("mandatory", true),
            notes = json.optString("notes", ""),
            minSupportedVersionCode = json.optInt("minSupportedVersionCode", 0)
        )
    }.getOrNull()

    // ------------------------------------------------------------- download

    private fun target(context: Context): File =
        File(File(context.cacheDir, UPDATE_DIR).apply { mkdirs() }, UPDATE_FILE)

    fun isDownloaded(context: Context, versionCode: Int): Boolean =
        verifiedFor == versionCode && target(context).length() > 0

    /**
     * Download the APK, reporting 0..100 (or -1 when the server sends no length), then verify
     * it. Returns null on success or a message a person can act on.
     */
    suspend fun download(
        context: Context,
        url: String,
        expectedVersionCode: Int,
        sha256: String,
        onProgress: (Int) -> Unit
    ): String? = withContext(Dispatchers.IO) {
        if (url.isBlank()) return@withContext "The update address is not configured on the server."
        val file = target(context)
        val partial = File(file.parentFile, "$UPDATE_FILE.part")
        verifiedFor = -1
        var conn: HttpURLConnection? = null
        try {
            conn = (URL(url).openConnection() as HttpURLConnection).apply {
                connectTimeout = 15_000
                readTimeout = 30_000
                instanceFollowRedirects = true
                setRequestProperty("Cache-Control", "no-cache")
            }
            if (conn.responseCode !in 200..299) {
                return@withContext "The update could not be downloaded (HTTP ${conn.responseCode})."
            }
            val type = conn.contentType.orEmpty()
            if (type.contains("text/html", ignoreCase = true)) {
                // The classic IIS mistake: a missing file answered with the portal's index.html.
                return@withContext "The server answered with a web page instead of the app. The APK is not published correctly."
            }
            val total = conn.contentLengthLong
            val digest = MessageDigest.getInstance("SHA-256")
            conn.inputStream.use { input ->
                partial.outputStream().use { out ->
                    val buffer = ByteArray(64 * 1024)
                    var read: Int
                    var done = 0L
                    var lastPct = -2
                    while (input.read(buffer).also { read = it } >= 0) {
                        out.write(buffer, 0, read)
                        digest.update(buffer, 0, read)
                        done += read
                        val pct = if (total > 0) ((done * 100) / total).toInt() else -1
                        if (pct != lastPct) {
                            lastPct = pct
                            withContext(Dispatchers.Main) { onProgress(pct) }
                        }
                    }
                }
            }

            val actual = digest.digest().joinToString("") { "%02x".format(it) }
            if (sha256.isNotBlank() && !sha256.equals(actual, ignoreCase = true)) {
                partial.delete()
                return@withContext "The download was damaged (checksum mismatch). Please try again."
            }

            file.delete()
            if (!partial.renameTo(file)) {
                partial.copyTo(file, overwrite = true)
                partial.delete()
            }

            verify(context, file, expectedVersionCode)?.let {
                file.delete()
                return@withContext it
            }
            verifiedFor = expectedVersionCode
            null
        } catch (t: Throwable) {
            Log.w(TAG, "update download failed", t)
            partial.delete()
            "The update could not be downloaded: ${t.message ?: "network error"}"
        } finally {
            runCatching { conn?.disconnect() }
        }
    }

    /**
     * The downloaded file must be THIS app (same package), newer than what is running, and —
     * where Android lets us read it from an archive — signed with the same key. Android would
     * refuse any of these anyway, but with "App not installed" and no reason.
     */
    @Suppress("DEPRECATION")
    private fun verify(context: Context, file: File, expectedVersionCode: Int): String? {
        val pm = context.packageManager
        val flags = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P)
            PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        val archive = pm.getPackageArchiveInfo(file.absolutePath, flags)
            ?: return "The downloaded file is not a valid Android app."

        if (archive.packageName != context.packageName) {
            return "The published app (${archive.packageName}) is a different app from this one (${context.packageName})."
        }

        val archiveCode = versionCodeOf(archive)
        if (archiveCode <= BuildConfig.VERSION_CODE) {
            return "The published app is version $archiveCode, which is not newer than this one (${BuildConfig.VERSION_CODE}). " +
                "The server's version.json is ahead of the APK it serves."
        }
        if (expectedVersionCode > 0 && archiveCode < expectedVersionCode) {
            return "The published app is version $archiveCode but the server announced $expectedVersionCode."
        }

        val installed = runCatching { pm.getPackageInfo(context.packageName, flags) }.getOrNull()
        val theirs = signerDigests(archive)
        val ours = installed?.let { signerDigests(it) }.orEmpty()
        if (theirs.isNotEmpty() && ours.isNotEmpty() && theirs.intersect(ours).isEmpty()) {
            return "The published app is signed with a different key, so Android will refuse it. " +
                "It must be built with this client's own keystore."
        }
        return null
    }

    @Suppress("DEPRECATION")
    private fun versionCodeOf(info: PackageInfo): Long =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) info.longVersionCode else info.versionCode.toLong()

    @Suppress("DEPRECATION")
    private fun signerDigests(info: PackageInfo): Set<String> {
        val sigs = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            val s = info.signingInfo ?: return emptySet()
            if (s.hasMultipleSigners()) s.apkContentsSigners else s.signingCertificateHistory
        } else {
            info.signatures
        } ?: return emptySet()
        val md = MessageDigest.getInstance("SHA-256")
        return sigs.map { sig -> md.digest(sig.toByteArray()).joinToString("") { "%02x".format(it) } }.toSet()
    }

    // -------------------------------------------------------------- install

    fun canInstall(context: Context): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.O || context.packageManager.canRequestPackageInstalls()

    /** Hand the verified file to Android's package installer. */
    fun install(activity: Activity): InstallResult {
        val file = target(activity)
        if (!file.exists() || file.length() == 0L) return InstallResult.Failed("The update has not been downloaded yet.")

        if (!canInstall(activity)) {
            // Android 8+: each app needs "Install unknown apps" before it may install anything.
            runCatching {
                activity.startActivity(
                    Intent(
                        Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                        Uri.parse("package:" + activity.packageName)
                    )
                )
            }
            return InstallResult.NeedsPermission
        }

        return try {
            val uri = FileProvider.getUriForFile(activity, activity.packageName + ".fileprovider", file)
            val intent = Intent(Intent.ACTION_VIEW)
                .setDataAndType(uri, "application/vnd.android.package-archive")
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
            activity.startActivity(intent)
            InstallResult.Started
        } catch (t: Throwable) {
            Log.w(TAG, "installer launch failed", t)
            InstallResult.Failed("Android's installer could not be opened: ${t.message}")
        }
    }

    /** Drop a downloaded APK once it is no longer needed (after the update, or a newer manifest). */
    fun cleanup(context: Context) {
        runCatching { File(context.cacheDir, UPDATE_DIR).deleteRecursively() }
        verifiedFor = -1
    }
}
