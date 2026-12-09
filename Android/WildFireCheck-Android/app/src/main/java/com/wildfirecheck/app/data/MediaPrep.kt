package com.wildfirecheck.app.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.os.Build
import android.provider.OpenableColumns
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.File

/**
 * Gets a picked photo, GIF or video ready for the chat.
 *  • Photos are shrunk to 1600 px and saved as a new JPEG: smaller upload, and the GPS location in the photo is gone.
 *  • GIFs are sent as they are, so they keep moving (up to 10 MB).
 *  • Videos are sent as they are (up to 50 MB and 3 minutes) with a preview picture; the server removes the
 *    location stored in the video.
 */
object MediaPrep {
    const val MAX_VIDEO_BYTES = 50L * 1024 * 1024
    const val MAX_GIF_BYTES = 10L * 1024 * 1024
    const val MAX_VIDEO_MS = 180_000L

    class Prepared(
        val kind: String,          // "photo", "gif" or "video"
        val file: File,            // what gets uploaded (in the app's cache)
        val mime: String,
        val fileName: String,
        val poster: ByteArray?,    // video preview (JPEG)
        val preview: Bitmap?,      // shown in the message box before sending
        val label: String,         // "Video · 12.4 MB · 0:32"
    )

    class PrepError(message: String) : Exception(message)

    suspend fun prepare(context: Context, uri: Uri): Prepared = withContext(Dispatchers.IO) {
        val cr = context.contentResolver
        val mime = cr.getType(uri) ?: "application/octet-stream"
        val size = cr.query(uri, arrayOf(OpenableColumns.SIZE), null, null, null)?.use { c -> if (c.moveToFirst() && !c.isNull(0)) c.getLong(0) else -1L } ?: -1L
        val dir = File(context.cacheDir, "chat-upload").apply { mkdirs(); listFiles()?.forEach { it.delete() } }

        when {
            mime.startsWith("video/") -> {
                if (size > MAX_VIDEO_BYTES) throw PrepError("That video is too large. Please choose one under 50 MB (about 1 minute of phone video).")
                val r = MediaMetadataRetriever()
                var poster: Bitmap? = null
                var ms = 0L
                try {
                    r.setDataSource(context, uri)
                    ms = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() ?: 0L
                    poster = r.getFrameAtTime(500_000, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)?.let { scale(it, 960) }
                } catch (_: Exception) { } finally { try { r.release() } catch (_: Exception) { } }
                if (ms > MAX_VIDEO_MS + 500) throw PrepError("Videos can be up to 3 minutes long.")
                val ext = if (mime.contains("webm")) "webm" else "mp4"
                val out = File(dir, "video.$ext")
                copy(context, uri, out, MAX_VIDEO_BYTES, "That video is too large. Please choose one under 50 MB.")
                Prepared("video", out, if (ext == "webm") "video/webm" else "video/mp4", "video.$ext", poster?.let { jpeg(it, 80) }, poster,
                    "Video · " + mb(out.length()) + (if (ms > 0) " · " + duration(ms) else ""))
            }
            mime == "image/gif" -> {
                if (size > MAX_GIF_BYTES) throw PrepError("That GIF is too large. Please choose one under 10 MB.")
                val out = File(dir, "animation.gif")
                copy(context, uri, out, MAX_GIF_BYTES, "That GIF is too large. Please choose one under 10 MB.")
                val first = try { BitmapFactory.decodeFile(out.path)?.let { scale(it, 480) } } catch (_: Exception) { null }
                Prepared("gif", out, "image/gif", "animation.gif", null, first, "GIF · " + mb(out.length()))
            }
            else -> {
                val bmp = decodePhoto(context, uri) ?: throw PrepError("That photo couldn't be opened. Try a JPG or PNG.")
                val small = scale(bmp, 1600)
                val out = File(dir, "photo.jpg").apply { writeBytes(jpeg(small, 82)) } // new JPEG: no location data
                Prepared("photo", out, "image/jpeg", "photo.jpg", null, scale(small, 480), "Photo · " + mb(out.length()))
            }
        }
    }

    private fun decodePhoto(context: Context, uri: Uri): Bitmap? = try {
        if (Build.VERSION.SDK_INT >= 28) {
            // Turns the photo the right way up (EXIF orientation) and decodes HEIC from newer phones
            ImageDecoder.decodeBitmap(ImageDecoder.createSource(context.contentResolver, uri)) { d, info, _ ->
                d.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
                val max = maxOf(info.size.width, info.size.height)
                if (max > 3200) d.setTargetSampleSize(max / 1600)
            }
        } else {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
            var sample = 1
            while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= 1600) sample *= 2
            context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample }) }
        }
    } catch (_: Exception) { null }

    private fun copy(context: Context, uri: Uri, out: File, max: Long, tooBig: String) {
        val input = context.contentResolver.openInputStream(uri) ?: throw PrepError("That file couldn't be opened.")
        input.use { i ->
            out.outputStream().use { o ->
                val buf = ByteArray(64 * 1024)
                var total = 0L
                while (true) {
                    val n = i.read(buf)
                    if (n < 0) break
                    total += n
                    if (total > max) { o.close(); out.delete(); throw PrepError(tooBig) }
                    o.write(buf, 0, n)
                }
            }
        }
    }

    private fun scale(b: Bitmap, max: Int): Bitmap {
        val m = maxOf(b.width, b.height)
        if (m <= max) return b
        val f = max.toFloat() / m
        return Bitmap.createScaledBitmap(b, (b.width * f).toInt().coerceAtLeast(1), (b.height * f).toInt().coerceAtLeast(1), true)
    }

    private fun jpeg(b: Bitmap, q: Int): ByteArray = ByteArrayOutputStream().also { b.compress(Bitmap.CompressFormat.JPEG, q, it) }.toByteArray()

    private fun mb(bytes: Long) = if (bytes >= 1_048_576) String.format(java.util.Locale.US, "%.1f MB", bytes / 1_048_576.0) else "${bytes / 1024} KB"

    private fun duration(ms: Long): String { val s = (ms + 500) / 1000; return "${s / 60}:${(s % 60).toString().padStart(2, '0')}" }
}
