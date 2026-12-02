package app.tutun

import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.net.URL
import java.io.File

internal object ReleaseUpdates {
    private const val releases = "https://github.com/r4babit/Tutun/releases"
    data class Release(val version: String, val notes: String)

    suspend fun latest(): Release? = withContext(Dispatchers.IO) {
        val request = URL("$releases/latest/download/Tutun-release.json").openConnection()
        request.connectTimeout = 15000
        request.readTimeout = 20000
        val manifest = JSONObject(request.getInputStream().bufferedReader().use { it.readText() })
        val version = manifest.getString("version")
        require(version.matches(Regex("[0-9]+[.][0-9]+[.][0-9]+")))
        val firstDifference = version.split('.').map(String::toInt).zip(BuildConfig.VERSION_NAME.split('.').map(String::toInt)).firstOrNull { it.first != it.second }
        if (firstDifference != null && firstDifference.first > firstDifference.second)
            Release(version, manifest.optJSONObject("notes")?.optString("android").orEmpty())
        else null
    }
    @Suppress("DEPRECATION")
    suspend fun download(ctx: Context, version: String, progress: (Long, Long) -> Unit): File = withContext(Dispatchers.IO) {
        val dir = File(ctx.cacheDir, "updates").apply { mkdirs() }
        val dest = File.createTempFile("Tutun-", ".apk", dir)
        try {
            val request = URL("$releases/download/v$version/Tutun-Android.apk").openConnection()
            request.connectTimeout = 15000
            request.readTimeout = 45000
            request.getInputStream().use { input -> dest.outputStream().use { output ->
                val buffer = ByteArray(131072)
                var total = 0L
                while (true) {
                    val read = input.read(buffer)
                    if (read < 0) break
                    total += read
                    require(total <= 314572800)
                    output.write(buffer, 0, read)
                    progress(total, request.contentLengthLong)
                }
            } }
            validate(ctx, version, dest)
            val ready = File(dir, "Tutun-$version.apk")
            check(dest.renameTo(ready)) { "Не удалось сохранить APK" }
            ready
        } catch (e: Exception) { dest.delete(); throw e }
    }

    suspend fun cached(ctx: Context, version: String): File? = withContext(Dispatchers.IO) {
        val file = File(ctx.cacheDir, "updates/Tutun-$version.apk")
        if (file.isFile && runCatching { validate(ctx, version, file) }.isSuccess) file else null
    }

    @Suppress("DEPRECATION")
    private fun validate(ctx: Context, version: String, dest: File) {
        val pm = ctx.packageManager
        val candidate = requireNotNull(pm.getPackageArchiveInfo(dest.path, PackageManager.GET_SIGNATURES))
        val existing = pm.getPackageInfo(ctx.packageName, PackageManager.GET_SIGNATURES)
        require(candidate.packageName == existing.packageName && candidate.versionName == version && candidate.versionCode > existing.versionCode)
        val trusted = existing.signatures.orEmpty().toSet()
        require(trusted.isNotEmpty() && trusted == candidate.signatures.orEmpty().toSet()) { "APK signing certificate mismatch" }
    }
}
