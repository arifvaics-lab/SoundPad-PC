using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundpadApp
{
    public class AudioDeviceInfo
    {
        public int DeviceId;
        public string Name;

        public override string ToString()
        {
            return Name;
        }
    }

    public enum PlaybackMode
    {
        Both,
        Headphones,
        Microphone
    }

    public class AudioEngine : IDisposable
    {
        private class ActivePlayback
        {
            public IntPtr WaveOutHandle;
            public volatile bool StopRequested;
            public Thread WorkerThread;
        }

        private readonly List<ActivePlayback> _activePlaybacks = new List<ActivePlayback>();
        private readonly object _lock = new object();

        public int MonitorDeviceId = -1;     // WAVE_MAPPER (Default)
        public int SecondaryDeviceId = -99;  // Disabled (-99)
        public float MasterVolume = 1.0f;    // 0.0 to 2.0
        public bool AllowOverlap = false;
        public bool SuppressSecondaryOutput = false;
        public PlaybackMode Mode = PlaybackMode.Both;
        public SharedMemoryRingBuffer SharedMicRing;

        public event Action<string> PlaybackStarted;
        public event Action PlaybackStopped;
        public event Action<string> PlaybackError;

        public static List<AudioDeviceInfo> GetOutputDevices()
        {
            List<AudioDeviceInfo> list = new List<AudioDeviceInfo>();
            list.Add(new AudioDeviceInfo { DeviceId = -1, Name = "Default Playback Device (Speakers/Headphones)" });

            int count = waveOutGetNumDevs();
            for (int i = 0; i < count; i++)
            {
                WAVEOUTCAPS caps = new WAVEOUTCAPS();
                if (waveOutGetDevCaps((IntPtr)i, ref caps, Marshal.SizeOf(typeof(WAVEOUTCAPS))) == 0)
                {
                    list.Add(new AudioDeviceInfo { DeviceId = i, Name = caps.szPname });
                }
            }
            return list;
        }

        public void Play(DecodedAudio audio, string displayName, float soundVolume)
        {
            if (audio == null || audio.PcmData == null || audio.PcmData.Length == 0)
                return;

            if (!AllowOverlap)
            {
                StopAll();
            }

            float effectiveVolume = MasterVolume * soundVolume;
            byte[] scaledPcm = ScalePcm16(audio.PcmData, effectiveVolume);

            if (PlaybackStarted != null)
                PlaybackStarted(displayName);

            bool playToHeadphones = (Mode == PlaybackMode.Headphones || Mode == PlaybackMode.Both) && MonitorDeviceId != -99;
            bool playToMic = (Mode == PlaybackMode.Microphone || Mode == PlaybackMode.Both);

            if (playToHeadphones)
            {
                StartDevicePlayback(MonitorDeviceId, scaledPcm, audio.SampleRate, audio.Channels, audio.BitsPerSample);
            }

            if (playToMic)
            {
                if (SharedMicRing != null && SharedMicRing.IsInitialized)
                {
                    StartSharedRingPlayback(scaledPcm, audio.SampleRate, audio.Channels);
                }

                bool suppressSecondary = SuppressSecondaryOutput && playToHeadphones;
                if (SecondaryDeviceId != -99 && SecondaryDeviceId != MonitorDeviceId && !suppressSecondary)
                {
                    StartDevicePlayback(SecondaryDeviceId, scaledPcm, audio.SampleRate, audio.Channels, audio.BitsPerSample);
                }
            }
        }

        public void StopAll()
        {
            List<ActivePlayback> snapshot;
            lock (_lock)
            {
                snapshot = new List<ActivePlayback>(_activePlaybacks);
            }

            foreach (ActivePlayback pb in snapshot)
            {
                pb.StopRequested = true;
                if (pb.WaveOutHandle != IntPtr.Zero)
                {
                    try { waveOutReset(pb.WaveOutHandle); } catch { }
                }
            }
            if (SharedMicRing != null) SharedMicRing.Clear();
        }

        private void StartSharedRingPlayback(byte[] pcm16, int sampleRate, int channels)
        {
            ActivePlayback pb = new ActivePlayback();
            lock (_lock)
            {
                _activePlaybacks.Add(pb);
            }

            Thread t = new Thread(delegate()
            {
                try
                {
                    int bytesPerSec = sampleRate * channels * 2;
                    int chunkBytes = Math.Max(channels * 2, (bytesPerSec / 50)); // 20ms chunks
                    chunkBytes -= (chunkBytes % (channels * 2));
                    int offset = 0;

                    while (!pb.StopRequested && offset < pcm16.Length)
                    {
                        int count = Math.Min(chunkBytes, pcm16.Length - offset);
                        byte[] slice = new byte[count];
                        Buffer.BlockCopy(pcm16, offset, slice, 0, count);
                        SharedMicRing.WritePcm16(slice, sampleRate, channels);
                        offset += count;
                        Thread.Sleep(18);
                    }
                }
                catch { }
                finally
                {
                    bool allDone = false;
                    lock (_lock)
                    {
                        _activePlaybacks.Remove(pb);
                        allDone = (_activePlaybacks.Count == 0);
                    }
                    if (allDone && PlaybackStopped != null)
                        PlaybackStopped();
                }
            });
            t.IsBackground = true;
            pb.WorkerThread = t;
            t.Start();
        }

        private void StartDevicePlayback(int deviceId, byte[] pcmData, int sampleRate, int channels, int bitsPerSample)
        {
            ActivePlayback pb = new ActivePlayback();
            lock (_lock)
            {
                _activePlaybacks.Add(pb);
            }

            Thread t = new Thread(delegate()
            {
                IntPtr hWaveOut = IntPtr.Zero;
                GCHandle dataHandle = GCHandle.Alloc(pcmData, GCHandleType.Pinned);
                GCHandle hdrHandle = new GCHandle();

                try
                {
                    WAVEFORMATEX fmt = new WAVEFORMATEX();
                    fmt.wFormatTag = 1; // PCM
                    fmt.nChannels = (ushort)channels;
                    fmt.nSamplesPerSec = (uint)sampleRate;
                    fmt.wBitsPerSample = (ushort)bitsPerSample;
                    fmt.nBlockAlign = (ushort)(channels * (bitsPerSample / 8));
                    fmt.nAvgBytesPerSec = (uint)(sampleRate * fmt.nBlockAlign);
                    fmt.cbSize = 0;

                    int res = waveOutOpen(out hWaveOut, deviceId, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
                    if (res != 0)
                    {
                        if (PlaybackError != null) PlaybackError(string.Format("waveOutOpen failed (device {0}, code {1})", deviceId, res));
                        return;
                    }

                    pb.WaveOutHandle = hWaveOut;

                    WAVEHDR hdr = new WAVEHDR();
                    hdr.lpData = dataHandle.AddrOfPinnedObject();
                    hdr.dwBufferLength = (uint)pcmData.Length;
                    hdr.dwFlags = 0;
                    hdr.dwLoops = 0;

                    hdrHandle = GCHandle.Alloc(hdr, GCHandleType.Pinned);
                    IntPtr hdrPtr = hdrHandle.AddrOfPinnedObject();

                    res = waveOutPrepareHeader(hWaveOut, hdrPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                    if (res != 0)
                    {
                        if (PlaybackError != null) PlaybackError(string.Format("waveOutPrepareHeader failed (code {0})", res));
                        return;
                    }

                    res = waveOutWrite(hWaveOut, hdrPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                    if (res != 0)
                    {
                        if (PlaybackError != null) PlaybackError(string.Format("waveOutWrite failed (code {0})", res));
                        return;
                    }

                    while (!pb.StopRequested)
                    {
                        WAVEHDR currentHdr = (WAVEHDR)Marshal.PtrToStructure(hdrPtr, typeof(WAVEHDR));
                        if ((currentHdr.dwFlags & WHDR_DONE) != 0)
                            break;
                        Thread.Sleep(15);
                    }

                    waveOutReset(hWaveOut);
                    waveOutUnprepareHeader(hWaveOut, hdrPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                }
                catch
                {
                    // Ignore playback errors on device disconnect
                }
                finally
                {
                    pb.WaveOutHandle = IntPtr.Zero;
                    if (hWaveOut != IntPtr.Zero)
                    {
                        try { waveOutClose(hWaveOut); } catch { }
                    }
                    if (hdrHandle.IsAllocated) hdrHandle.Free();
                    if (dataHandle.IsAllocated) dataHandle.Free();

                    bool allDone = false;
                    lock (_lock)
                    {
                        _activePlaybacks.Remove(pb);
                        allDone = (_activePlaybacks.Count == 0);
                    }

                    if (allDone && PlaybackStopped != null)
                    {
                        PlaybackStopped();
                    }
                }
            });

            t.IsBackground = true;
            pb.WorkerThread = t;
            t.Start();
        }

        private static byte[] ScalePcm16(byte[] src, float gain)
        {
            if (Math.Abs(gain - 1.0f) < 0.01f)
            {
                byte[] copy = new byte[src.Length];
                Buffer.BlockCopy(src, 0, copy, 0, src.Length);
                return copy;
            }

            byte[] dst = new byte[src.Length];
            int sampleCount = src.Length / 2;
            for (int i = 0; i < sampleCount; i++)
            {
                short sample = (short)(src[i * 2] | (src[i * 2 + 1] << 8));
                int scaled = (int)(sample * gain);
                if (scaled > 32767) scaled = 32767;
                else if (scaled < -32768) scaled = -32768;
                dst[i * 2] = (byte)(scaled & 0xFF);
                dst[i * 2 + 1] = (byte)((scaled >> 8) & 0xFF);
            }
            return dst;
        }

        public void Dispose()
        {
            StopAll();
        }

        private const int WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct WAVEOUTCAPS
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
            public uint dwSupport;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern int waveOutGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Auto)]
        private static extern int waveOutGetDevCaps(IntPtr uDeviceID, ref WAVEOUTCAPS pwoc, int cbwoc);

        [DllImport("winmm.dll")]
        private static extern int waveOutOpen(out IntPtr phwo, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, int fdwOpen);

        [DllImport("winmm.dll")]
        private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveOutReset(IntPtr hwo);

        [DllImport("winmm.dll")]
        private static extern int waveOutClose(IntPtr hwo);
    }
}
