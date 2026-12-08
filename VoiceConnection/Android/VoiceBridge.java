package io.watchtorrent.voice;

import android.Manifest;
import android.content.Context;
import android.content.pm.PackageManager;
import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.AudioTrack;
import android.media.MediaRecorder;
import android.media.audiofx.AcousticEchoCanceler;
import android.media.audiofx.NoiseSuppressor;
import android.os.Process;
import android.util.Log;
import io.github.pytgcalls.*;
import io.github.pytgcalls.media.*;
import io.github.pytgcalls.models.Frame;
import io.github.pytgcalls.models.FrameData;
import io.github.pytgcalls.p2p.RTCServer;
import java.lang.ref.WeakReference;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Small Java boundary; ICE stays in WebRTC while Android audio uses standard media AudioTrack
 * (never call mode / earpiece) and AudioRecord (MIC) so the phone does not enter voice-call mode.
 */
public final class VoiceBridge implements AutoCloseable {
    private static final int PLAYBACK_SAMPLE_RATE = 48000;
    private static final int[] CAPTURE_SAMPLE_RATES = { 48000, 44100, 16000 };
    private static final int CHANNELS = 1;
    private static final int PLAYBACK_FRAME_BYTES = (PLAYBACK_SAMPLE_RATE / 100) * 2 * CHANNELS;

    private final ArrayBlockingQueue<byte[]> events = new ArrayBlockingQueue<>(256);
    private final ArrayBlockingQueue<byte[]> playbackQueue = new ArrayBlockingQueue<>(24);
    private final Object captureLock = new Object();
    private final Context appContext;
    private final NTgCalls engine;
    private static final AtomicLong nextCall = new AtomicLong();
    private static final ConcurrentHashMap<Long, WeakReference<VoiceBridge>> sessions = new ConcurrentHashMap<>();
    private static NTgCalls sharedEngine;
    private final long call = nextCall.incrementAndGet();
    private AudioTrack playbackTrack;
    private Thread playbackThread;
    private volatile boolean closed, overflow, capturing;
    private boolean microphoneConfigured;
    private int captureSampleRate;
    private AudioRecord audioRecord;
    private AcousticEchoCanceler echoCanceler;
    private NoiseSuppressor noiseSuppressor;
    private Thread captureThread;

    private static synchronized NTgCalls getEngine(Context context) {
        if (sharedEngine != null) return sharedEngine;
        try {
            Class.forName("org.webrtc.ContextUtils").getMethod("initialize", Context.class)
                .invoke(null, context.getApplicationContext());
        } catch (ReflectiveOperationException error) { throw new IllegalStateException(error); }
        NTgCalls instance = new NTgCalls();
        // Native JNI callbacks own global references. Route through weak per-call entries so closed calls
        // cannot retain their bridge, audio buffers or activities until process exit.
        instance.onSignalingData((id, data) -> {
            WeakReference<VoiceBridge> entry = sessions.get(id);
            VoiceBridge bridge = entry == null ? null : entry.get();
            if (bridge == null) return;
            if (data.length > 65536) { bridge.overflow = true; return; }
            byte[] event = new byte[data.length + 1];
            event[0] = 1;
            System.arraycopy(data, 0, event, 1, data.length);
            bridge.offer(event);
        });
        instance.onConnectionChange((id, info) -> {
            WeakReference<VoiceBridge> entry = sessions.get(id);
            VoiceBridge bridge = entry == null ? null : entry.get();
            if (bridge == null) return;
            if (info.kind != ConnectionKind.NORMAL) return;
            byte state;
            switch (info.state) {
                case CONNECTED: state = 2; break;
                case CONNECTING: state = 0; break;
                default: state = 3; break;
            }
            bridge.offer(new byte[] { 2, state });
        });
        instance.onFrames((id, mode, device, frames) -> {
            if (mode != StreamMode.PLAYBACK || frames == null || frames.isEmpty()) return;
            WeakReference<VoiceBridge> entry = sessions.get(id);
            VoiceBridge bridge = entry == null ? null : entry.get();
            if (bridge != null) bridge.enqueuePlayback(frames);
        });
        sharedEngine = instance;
        return instance;
    }

    public VoiceBridge(Context context, byte[] key, boolean outgoing, String relayHost, int relayPort, String relayUser, String relayPassword, boolean relayOnly) {
        appContext = context.getApplicationContext();
        engine = getEngine(appContext);
        sessions.put(call, new WeakReference<>(this));
        AudioTrack track = null;
        Thread player = null;
        try {
            int minPlayback = AudioTrack.getMinBufferSize(PLAYBACK_SAMPLE_RATE, AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_16BIT);
            if (minPlayback <= 0) throw new IllegalStateException("AudioTrack buffer size unavailable");
            int playbackBuffer = Math.max(minPlayback, PLAYBACK_FRAME_BYTES * 8);
            track = new AudioTrack.Builder()
                .setAudioAttributes(new AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                    .build())
                .setAudioFormat(new AudioFormat.Builder()
                    .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setSampleRate(PLAYBACK_SAMPLE_RATE)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                    .build())
                .setBufferSizeInBytes(playbackBuffer)
                .setTransferMode(AudioTrack.MODE_STREAM)
                .build();
            if (track.getState() != AudioTrack.STATE_INITIALIZED) {
                throw new IllegalStateException("AudioTrack could not initialize");
            }
            track.play();
            playbackTrack = track;
            player = new Thread(this::runPlayback, "WatchTorrent-VoicePlayback");
            player.setDaemon(true);
            playbackThread = player;
            player.start();

            engine.createP2pCall(call);
            engine.skipExchange(call, key, outgoing);
            engine.setStreamSources(call, StreamMode.PLAYBACK,
                new MediaDescription(new AudioDescription(MediaSource.EXTERNAL, PLAYBACK_SAMPLE_RATE, CHANNELS, "", false), null, null, null));
            engine.mute(call);
            ArrayList<RTCServer> servers = new ArrayList<>();
            servers.add(new RTCServer(1, "stun.l.google.com", "", 19302, "", "", false, true, false, null));
            if (!relayHost.isEmpty()) servers.add(new RTCServer(2, relayHost, "", relayPort, relayUser, relayPassword, true, false, false, null));
            engine.connectP2p(call, servers, Collections.singletonList("13.0.0"), !relayOnly, null);
        } catch (RuntimeException | Error error) {
            if (player == null && track != null) {
                try { track.release(); } catch (Throwable ignored) { }
            }
            try { close(); } catch (Throwable ignored) { }
            throw error;
        }
    }

    private void enqueuePlayback(List<Frame> frames) {
        if (closed) return;
        byte[] pcm = extractPcm(frames);
        if (pcm == null || pcm.length == 0) return;
        while (!playbackQueue.offer(pcm)) {
            if (closed) return;
            playbackQueue.poll();
        }
    }

    private static byte[] extractPcm(List<Frame> frames) {
        if (frames.size() == 1) return frames.get(0).data;
        int maxLen = 0;
        for (int i = 0; i < frames.size(); i++) {
            byte[] data = frames.get(i).data;
            if (data != null && data.length > maxLen) maxLen = data.length;
        }
        if (maxLen < 2) return null;
        int sampleCount = maxLen / 2;
        int[] mixed = new int[sampleCount];
        for (int i = 0; i < frames.size(); i++) {
            byte[] data = frames.get(i).data;
            if (data == null) continue;
            int count = data.length / 2;
            for (int s = 0; s < count; s++) {
                int lo = data[s * 2] & 0xFF;
                int hi = data[s * 2 + 1];
                mixed[s] += (short) ((hi << 8) | lo);
            }
        }
        byte[] out = new byte[sampleCount * 2];
        for (int s = 0; s < sampleCount; s++) {
            int clamped = Math.max(Short.MIN_VALUE, Math.min(Short.MAX_VALUE, mixed[s]));
            out[s * 2] = (byte) (clamped & 0xFF);
            out[s * 2 + 1] = (byte) ((clamped >> 8) & 0xFF);
        }
        return out;
    }

    private void runPlayback() {
        try {
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO);
        } catch (Throwable ignored) { }
        try {
            while (!closed) {
                byte[] pcm = playbackQueue.poll(100, TimeUnit.MILLISECONDS);
                if (pcm == null || closed) continue;
                playbackTrack.write(pcm, 0, pcm.length);
            }
        } catch (InterruptedException ignored) {
        } catch (Throwable ignored) {
        } finally {
            try { playbackTrack.pause(); } catch (Throwable ignored) { }
            try { playbackTrack.flush(); } catch (Throwable ignored) { }
            try { playbackTrack.stop(); } catch (Throwable ignored) { }
            try { playbackTrack.release(); } catch (Throwable ignored) { }
        }
    }

    private void offer(byte[] event) {
        if (!closed && !events.offer(event)) overflow = true;
    }

    public byte[] readEvent() {
        if (overflow) throw new IllegalStateException("VoiceConnection event queue overflow");
        return events.poll();
    }

    public void receive(byte[] data) {
        if (closed) throw new IllegalStateException("VoiceConnection is closed");
        engine.sendSignalingData(call, data);
    }

    public void setMuted(boolean muted) {
        synchronized (captureLock) {
            if (closed) throw new IllegalStateException("VoiceConnection is closed");
            if (muted) {
                stopCaptureLocked();
                engine.mute(call);
                return;
            }
            if (appContext.checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
                throw new IllegalStateException("Microphone permission not granted");
            }
            if (capturing && captureThread != null && captureThread.isAlive()) {
                engine.unmute(call);
                return;
            }
            startCaptureLocked();
        }
    }

    private void startCaptureLocked() {
        AudioRecord recorder = null;
        int selectedRate = 0;
        int frameBytes = 0;
        for (int rate : CAPTURE_SAMPLE_RATES) {
            int minBytes = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
            if (minBytes <= 0) continue;
            int chunk = (rate / 100) * 2 * CHANNELS;
            int bufferBytes = Math.max(minBytes, chunk * 8);
            AudioRecord candidate = null;
            try {
                candidate = new AudioRecord.Builder()
                    .setAudioSource(MediaRecorder.AudioSource.MIC)
                    .setAudioFormat(new AudioFormat.Builder()
                        .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                        .setSampleRate(rate)
                        .setChannelMask(AudioFormat.CHANNEL_IN_MONO)
                        .build())
                    .setBufferSizeInBytes(bufferBytes)
                    .build();
                if (candidate.getState() == AudioRecord.STATE_INITIALIZED) {
                    recorder = candidate;
                    selectedRate = rate;
                    frameBytes = chunk;
                    break;
                }
                candidate.release();
            } catch (RuntimeException ignored) {
                if (candidate != null) {
                    try { candidate.release(); } catch (Throwable ignored2) { }
                }
            }
        }
        if (recorder == null) {
            throw new IllegalStateException("Microphone AudioRecord could not initialize");
        }

        AcousticEchoCanceler aec = null;
        NoiseSuppressor ns = null;
        try {
            int sessionId = recorder.getAudioSessionId();
            if (AcousticEchoCanceler.isAvailable()) {
                aec = AcousticEchoCanceler.create(sessionId);
                if (aec != null) aec.setEnabled(true);
            }
            if (NoiseSuppressor.isAvailable()) {
                ns = NoiseSuppressor.create(sessionId);
                if (ns != null) ns.setEnabled(true);
            }
        } catch (Throwable ignored) { }

        try {
            if (!microphoneConfigured || captureSampleRate != selectedRate) {
                engine.setStreamSources(call, StreamMode.CAPTURE,
                    new MediaDescription(new AudioDescription(MediaSource.EXTERNAL, selectedRate, CHANNELS, "", false), null, null, null));
                captureSampleRate = selectedRate;
                microphoneConfigured = true;
            }
            recorder.startRecording();
            if (recorder.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING) {
                throw new IllegalStateException("Microphone recording failed to start");
            }
            engine.unmute(call);

            audioRecord = recorder;
            echoCanceler = aec;
            noiseSuppressor = ns;
            capturing = true;
            final AudioRecord activeRecorder = recorder;
            final int activeFrameBytes = frameBytes;
            Thread reader = new Thread(() -> runCapture(activeRecorder, activeFrameBytes), "WatchTorrent-VoiceCapture");
            reader.setDaemon(true);
            captureThread = reader;
            reader.start();
        } catch (RuntimeException | Error error) {
            capturing = false;
            releaseCaptureResources(recorder, aec, ns);
            throw error;
        }
    }

    private void runCapture(AudioRecord recorder, int frameBytes) {
        try {
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO);
        } catch (Throwable ignored) { }
        byte[] pcm = new byte[frameBytes];
        FrameData frameData = new FrameData(0L, VideoRotation.VIDEO_ROTATION_0, 0, 0);
        // Level diagnostics (logcat tag WatchTorrentVoice): digital silence means the OS gave us a muted mic.
        double levelSum = 0;
        int levelPeak = 0, levelFrames = 0;
        long levelSamples = 0;
        while (capturing && !closed) {
            int offset = 0;
            while (offset < frameBytes && capturing && !closed) {
                int read = recorder.read(pcm, offset, frameBytes - offset);
                if (read > 0) {
                    offset += read;
                    continue;
                }
                if (read < 0) {
                    capturing = false;
                    break;
                }
                try { Thread.sleep(2); } catch (InterruptedException ignored) { break; }
            }
            if (offset == frameBytes && capturing && !closed) {
                for (int i = 0; i + 1 < frameBytes; i += 2) {
                    int sample = (short) ((pcm[i + 1] << 8) | (pcm[i] & 0xFF));
                    levelSum += (double) sample * sample;
                    levelPeak = Math.max(levelPeak, Math.abs(sample));
                }
                levelSamples += frameBytes / 2;
                if (++levelFrames == 500) {
                    double rms = Math.sqrt(levelSum / Math.max(1, levelSamples)) / 32768.0;
                    Log.i("WatchTorrentVoice", String.format(java.util.Locale.ROOT,
                        "capture %d Hz: rms %.1f dBFS, peak %.1f dBFS", captureSampleRate,
                        rms > 0 ? 20 * Math.log10(rms) : Double.NEGATIVE_INFINITY,
                        levelPeak > 0 ? 20 * Math.log10(levelPeak / 32768.0) : Double.NEGATIVE_INFINITY));
                    levelSum = 0; levelPeak = 0; levelFrames = 0; levelSamples = 0;
                }
                try {
                    engine.sendExternalFrame(call, StreamDevice.MICROPHONE, pcm, frameData);
                } catch (Throwable ignored) {
                    if (closed || !capturing) break;
                }
            }
        }
    }

    private void stopCaptureLocked() {
        capturing = false;
        AudioRecord recorder = audioRecord;
        AcousticEchoCanceler aec = echoCanceler;
        NoiseSuppressor ns = noiseSuppressor;
        Thread reader = captureThread;
        audioRecord = null;
        echoCanceler = null;
        noiseSuppressor = null;
        captureThread = null;
        if (recorder != null) {
            try { recorder.stop(); } catch (Throwable ignored) { }
        }
        if (reader != null) {
            reader.interrupt();
            try { reader.join(500); } catch (InterruptedException ignored) { }
        }
        releaseCaptureResources(recorder, aec, ns);
    }

    private static void releaseCaptureResources(AudioRecord recorder, AcousticEchoCanceler aec, NoiseSuppressor ns) {
        if (aec != null) { try { aec.release(); } catch (Throwable ignored) { } }
        if (ns != null) { try { ns.release(); } catch (Throwable ignored) { } }
        if (recorder != null) { try { recorder.release(); } catch (Throwable ignored) { } }
    }

    public long captureTime() { return engine.time(call, StreamMode.CAPTURE); }
    public long playbackTime() { return engine.time(call, StreamMode.PLAYBACK); }

    @Override public void close() {
        if (closed) return;
        closed = true;
        synchronized (captureLock) {
            stopCaptureLocked();
        }
        playbackQueue.clear();
        if (playbackTrack != null) {
            try { playbackTrack.pause(); } catch (Throwable ignored) { }
            try { playbackTrack.flush(); } catch (Throwable ignored) { }
        }
        if (playbackThread != null) {
            playbackThread.interrupt();
            try { playbackThread.join(500); } catch (InterruptedException ignored) { }
        }
        sessions.remove(call);
        events.clear();
        engine.stop(call);
    }
}
