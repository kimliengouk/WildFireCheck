package com.wildfirecheck.app.data

import android.content.Context
import android.media.MediaRecorder
import android.os.Build
import android.os.SystemClock
import java.io.File

/**
 * Records a voice message for the chat: AAC sound in an .m4a file (small, plays on iPhone, Android and every browser).
 * About 0.5 MB per minute. Up to 3 minutes (the chat screen stops it automatically).
 */
class VoiceRecorder(private val context: Context) {
    private var recorder: MediaRecorder? = null
    private var file: File? = null
    private var startedAt = 0L

    val isRecording get() = recorder != null
    /** Milliseconds recorded so far */
    val elapsedMs get() = if (recorder == null) 0L else SystemClock.elapsedRealtime() - startedAt

    fun start() {
        cancel()
        val dir = File(context.cacheDir, "chat-voice").apply { mkdirs(); listFiles()?.forEach { it.delete() } }
        val out = File(dir, "voice-${System.currentTimeMillis()}.m4a")
        val r = if (Build.VERSION.SDK_INT >= 31) MediaRecorder(context) else @Suppress("DEPRECATION") MediaRecorder()
        try {
            r.setAudioSource(MediaRecorder.AudioSource.MIC)
            r.setOutputFormat(MediaRecorder.OutputFormat.MPEG_4)
            r.setAudioEncoder(MediaRecorder.AudioEncoder.AAC)
            r.setAudioChannels(1)
            r.setAudioSamplingRate(44_100)
            r.setAudioEncodingBitRate(64_000)
            r.setOutputFile(out.path)
            r.prepare()
            r.start()
        } catch (e: Exception) {
            try { r.release() } catch (_: Exception) { }
            out.delete()
            throw MediaPrep.PrepError("The microphone couldn't be started. Another app may be using it.")
        }
        recorder = r
        file = out
        startedAt = SystemClock.elapsedRealtime()
    }

    /** Stops and returns the recording, or null if it was too short. */
    fun stop(): MediaPrep.Prepared? {
        val r = recorder ?: return null
        val out = file
        val ms = elapsedMs
        recorder = null
        file = null
        val ok = try { r.stop(); true } catch (_: Exception) { false } // stop() throws if nothing was recorded
        try { r.release() } catch (_: Exception) { }
        if (!ok || out == null || ms < 700) { out?.delete(); return null }
        val s = (ms + 500) / 1000
        return MediaPrep.Prepared("voice", out, "audio/mp4", "voice.m4a", null, null,
            "Voice message · ${s / 60}:${(s % 60).toString().padStart(2, '0')}")
    }

    fun cancel() {
        recorder?.let { r -> try { r.stop() } catch (_: Exception) { }; try { r.release() } catch (_: Exception) { } }
        recorder = null
        file?.delete()
        file = null
    }

    companion object {
        const val MAX_MS = 180_000L
    }
}
