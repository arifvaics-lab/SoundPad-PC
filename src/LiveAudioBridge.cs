using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundpadApp
{
    public class LiveAudioBridge : IDisposable
    {
        private volatile bool _running;
        private Thread _workerThread;

        public int TargetOutputDeviceId = -99; // Virtual Mic waveOut device ID
        public int MonitorDeviceId = -1;       // Speakers waveOut device ID (-1 = default)
        public int MicInputDeviceId = -1;      // Mic waveIn device ID (-1 = default)
        public volatile bool EnableLiveAudio = false;
        public volatile bool MixMicrophone = true;
        public volatile float LiveVolume = 1.0f;
        public volatile float MicVolume = 1.0f;
        public SharedMemoryRingBuffer SharedMicRing;

        public bool IsRunning { get { return _running; } }

        public event Action<float> LevelChanged;
        public event Action<string> StatusError;

        public void Start()
        {
            if (_running) return;
            if (TargetOutputDeviceId == -99 && !EnableLiveAudio) return;

            _running = true;
            _workerThread = new Thread(CaptureAndStreamLoop);
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.IsBackground = true;
            _workerThread.Start();
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;
            if (_workerThread != null && _workerThread.IsAlive)
            {
                _workerThread.Join(1500);
            }
            if (LevelChanged != null) LevelChanged(0f);
        }

        private void CaptureAndStreamLoop()
        {
            IMMDeviceEnumerator enumerator = null;

            IMMDevice outDevice = null;
            IAudioClient outAudioClient = null;
            IAudioRenderClient outRenderClient = null;
            IntPtr outMixFmtPtr = IntPtr.Zero;

            IMMDevice loopDevice = null;
            IAudioClient loopAudioClient = null;
            IAudioCaptureClient loopCaptureClient = null;
            IntPtr loopMixFmtPtr = IntPtr.Zero;

            IMMDevice micDevice = null;
            IAudioClient micAudioClient = null;
            IAudioCaptureClient micCaptureClient = null;
            IntPtr micMixFmtPtr = IntPtr.Zero;

            IntPtr hWaveIn = IntPtr.Zero; // Fallback only if WASAPI mic fails

            const int inPoolCount = 6;
            byte[][] inBuffers = new byte[inPoolCount][];
            GCHandle[] inDataHandles = new GCHandle[inPoolCount];
            GCHandle[] inHdrHandles = new GCHandle[inPoolCount];

            Queue<float> micQueueL = new Queue<float>(8192);
            Queue<float> micQueueR = new Queue<float>(8192);
            Queue<float> loopQueueL = new Queue<float>(8192);
            Queue<float> loopQueueR = new Queue<float>(8192);

            bool timerPeriodSet = false;
            try
            {
                try { timeBeginPeriod(1); timerPeriodSet = true; } catch { }

                Type enumType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType);

                Guid iidAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
                Guid iidCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
                Guid iidRenderClient = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");

                int outRate = 48000, outChannels = 2, outBits = 32;
                bool outIsFloat = true;
                uint outBufferFrames = 4800;

                // 1. Open Virtual Mic output via WASAPI Shared Mode (zero winmm packet drops!)
                if (TargetOutputDeviceId != -99)
                {
                    string outWaveName = GetWaveOutDeviceName(TargetOutputDeviceId);
                    outDevice = MatchEndpointByPrefix(enumerator, 0, outWaveName);
                    if (outDevice == null)
                    {
                        throw new Exception("Virtual Mic device not found: " +
                            (string.IsNullOrEmpty(outWaveName) ? ("Device " + TargetOutputDeviceId) : outWaveName));
                    }

                    object outAcObj;
                    int hr = outDevice.Activate(ref iidAudioClient, 1, IntPtr.Zero, out outAcObj);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    outAudioClient = (IAudioClient)outAcObj;

                    hr = outAudioClient.GetMixFormat(out outMixFmtPtr);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    ParseMixFormat(outMixFmtPtr, out outRate, out outChannels, out outBits, out outIsFloat);

                    hr = outAudioClient.Initialize(0, 0, 1000000, 0, outMixFmtPtr, IntPtr.Zero);
                    if (hr < 0)
                    {
                        throw new Exception(string.Format(
                            "Could not open Virtual Mic '{0}' (HRESULT 0x{1:X8}). Make sure no other app holds it in Exclusive Mode.",
                            GetDeviceFriendlyName(outDevice), hr));
                    }

                    hr = outAudioClient.GetBufferSize(out outBufferFrames);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                    object outRcObj;
                    hr = outAudioClient.GetService(ref iidRenderClient, out outRcObj);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    outRenderClient = (IAudioRenderClient)outRcObj;
                }

                // 2. Initialize WASAPI Loopback if Live Desktop Audio is enabled
                int loopRate = outRate, loopChannels = 2, loopBits = 32;
                bool loopIsFloat = true;

                if (EnableLiveAudio)
                {
                    loopDevice = ResolveEndpointByWaveOutName(enumerator, 0, MonitorDeviceId);
                    if (loopDevice == null)
                        throw new Exception("No active Windows playback device found for Live Audio.");

                    string loopbackName = GetDeviceFriendlyName(loopDevice);
                    string targetName = GetWaveOutDeviceName(TargetOutputDeviceId);
                    if (!string.IsNullOrEmpty(targetName) && !string.IsNullOrEmpty(loopbackName))
                    {
                        string lowLoop = loopbackName.ToLowerInvariant();
                        string lowTarget = targetName.ToLowerInvariant();
                        string prefix = lowTarget.Length > 14 ? lowTarget.Substring(0, 14) : lowTarget;
                        if (lowLoop.StartsWith(prefix) || (lowLoop.Contains("cable input") && lowTarget.Contains("cable input")))
                        {
                            throw new Exception(
                                "Windows Default Speaker is currently set to '" + loopbackName + "'.\n\n" +
                                "Please set your real Headphones/Speakers as the Windows Default Playback Device so you can hear YouTube/TikTok and avoid feedback.");
                        }
                    }

                    object acObj;
                    int hr = loopDevice.Activate(ref iidAudioClient, 1, IntPtr.Zero, out acObj);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    loopAudioClient = (IAudioClient)acObj;

                    hr = loopAudioClient.GetMixFormat(out loopMixFmtPtr);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    ParseMixFormat(loopMixFmtPtr, out loopRate, out loopChannels, out loopBits, out loopIsFloat);

                    // AUDCLNT_SHAREMODE_SHARED = 0, AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000
                    hr = loopAudioClient.Initialize(0, 0x00020000, 1000000, 0, loopMixFmtPtr, IntPtr.Zero);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                    object ccObj;
                    hr = loopAudioClient.GetService(ref iidCaptureClient, out ccObj);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    loopCaptureClient = (IAudioCaptureClient)ccObj;
                }

                // 3. Initialize Microphone via WASAPI (zero MME jitter) with waveIn fallback
                int micRate = outRate, micChannels = 2, micBits = 32;
                bool micIsFloat = true;
                bool usingWasapiMic = false;

                if (MixMicrophone && outRenderClient != null)
                {
                    try
                    {
                        micDevice = ResolveEndpointByWaveInName(enumerator, MicInputDeviceId);
                        if (micDevice != null)
                        {
                            object micAcObj;
                            int hr = micDevice.Activate(ref iidAudioClient, 1, IntPtr.Zero, out micAcObj);
                            if (hr >= 0)
                            {
                                micAudioClient = (IAudioClient)micAcObj;
                                hr = micAudioClient.GetMixFormat(out micMixFmtPtr);
                                if (hr >= 0)
                                {
                                    ParseMixFormat(micMixFmtPtr, out micRate, out micChannels, out micBits, out micIsFloat);
                                    hr = micAudioClient.Initialize(0, 0, 1000000, 0, micMixFmtPtr, IntPtr.Zero);
                                    if (hr >= 0)
                                    {
                                        object micCcObj;
                                        hr = micAudioClient.GetService(ref iidCaptureClient, out micCcObj);
                                        if (hr >= 0)
                                        {
                                            micCaptureClient = (IAudioCaptureClient)micCcObj;
                                            usingWasapiMic = true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch
                    {
                        usingWasapiMic = false;
                    }

                    if (!usingWasapiMic)
                    {
                        if (micCaptureClient != null) { Marshal.ReleaseComObject(micCaptureClient); micCaptureClient = null; }
                        if (micAudioClient != null) { Marshal.ReleaseComObject(micAudioClient); micAudioClient = null; }
                        if (micDevice != null) { Marshal.ReleaseComObject(micDevice); micDevice = null; }

                        int inErr;
                        micRate = outRate;
                        micChannels = 1;
                        micBits = 16;
                        micIsFloat = false;
                        hWaveIn = OpenWaveInWithFallback(MicInputDeviceId, ref micRate, out inErr);
                        if (hWaveIn == IntPtr.Zero)
                        {
                            if (!EnableLiveAudio)
                            {
                                throw new Exception(string.Format(
                                    "Could not open Microphone input (error {0}). Check Windows Privacy -> Microphone permissions.",
                                    inErr));
                            }
                        }
                        else
                        {
                            int inBufBytes = Math.Max(320, (micRate / 100) * 2);
                            for (int i = 0; i < inPoolCount; i++)
                            {
                                inBuffers[i] = new byte[inBufBytes];
                                inDataHandles[i] = GCHandle.Alloc(inBuffers[i], GCHandleType.Pinned);
                                WAVEHDR ih = new WAVEHDR
                                {
                                    lpData = inDataHandles[i].AddrOfPinnedObject(),
                                    dwBufferLength = (uint)inBufBytes
                                };
                                inHdrHandles[i] = GCHandle.Alloc(ih, GCHandleType.Pinned);
                                waveInPrepareHeader(hWaveIn, inHdrHandles[i].AddrOfPinnedObject(), Marshal.SizeOf(typeof(WAVEHDR)));
                                waveInAddBuffer(hWaveIn, inHdrHandles[i].AddrOfPinnedObject(), Marshal.SizeOf(typeof(WAVEHDR)));
                            }
                            waveInStart(hWaveIn);
                        }
                    }
                }

                if (outAudioClient != null)
                {
                    int hr = outAudioClient.Start();
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                }
                if (loopAudioClient != null)
                {
                    int hr = loopAudioClient.Start();
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                }
                if (micAudioClient != null)
                {
                    int hr = micAudioClient.Start();
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                }

                int chunkFrames = Math.Max(128, outRate / 100); // 10ms = 480 frames at 48kHz
                int targetMicBuffer = chunkFrames * 4;  // 40ms cushion -> zero underruns
                int lowMicThreshold = chunkFrames * 2;  // 20ms
                int highMicThreshold = chunkFrames * 6; // 60ms
                int maxMicBuffer = chunkFrames * 12;    // 120ms hard cap

                int targetLoopBuffer = chunkFrames * 3; // 30ms
                int lowLoopThreshold = chunkFrames * 1;
                int highLoopThreshold = chunkFrames * 6;
                int maxLoopBuffer = chunkFrames * 12;

                uint targetRenderPadding = (uint)Math.Min(outBufferFrames - 64, (uint)(chunkFrames * 3)); // 30ms WASAPI render cushion
                uint minRenderWrite = (uint)Math.Max(64, chunkFrames / 2);

                bool micPrimed = false;
                bool loopPrimed = false;
                float lastMicL = 0f, lastMicR = 0f;
                float lastLoopL = 0f, lastLoopR = 0f;

                int meterSamples = 0;
                int meterInterval = Math.Max(480, outRate / 20); // ~50ms
                float meterPeak = 0f;

                while (_running)
                {
                    // A. Drain Microphone packets
                    if (usingWasapiMic && micCaptureClient != null)
                    {
                        DrainCaptureClient(
                            micCaptureClient, micChannels, micBits, micIsFloat,
                            micRate, outRate, micQueueL, micQueueR, true);
                        TrimQueueIfExtreme(micQueueL, micQueueR, maxMicBuffer, targetMicBuffer);
                    }
                    else if (hWaveIn != IntPtr.Zero)
                    {
                        for (int i = 0; i < inPoolCount; i++)
                        {
                            IntPtr ihPtr = inHdrHandles[i].AddrOfPinnedObject();
                            WAVEHDR ih = (WAVEHDR)Marshal.PtrToStructure(ihPtr, typeof(WAVEHDR));
                            if ((ih.dwFlags & WHDR_DONE) != 0)
                            {
                                int cnt = (int)ih.dwBytesRecorded / 2;
                                if (cnt > 0)
                                    EnqueueMono16Resampled(inBuffers[i], cnt, micRate, outRate, micQueueL, micQueueR);

                                ih.dwFlags &= ~WHDR_DONE;
                                ih.dwBytesRecorded = 0;
                                Marshal.StructureToPtr(ih, ihPtr, false);
                                waveInAddBuffer(hWaveIn, ihPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                            }
                        }
                        TrimQueueIfExtreme(micQueueL, micQueueR, maxMicBuffer, targetMicBuffer);
                    }

                    // B. Drain Loopback packets
                    if (loopCaptureClient != null)
                    {
                        DrainCaptureClient(
                            loopCaptureClient, loopChannels, loopBits, loopIsFloat,
                            loopRate, outRate, loopQueueL, loopQueueR, false);
                        TrimQueueIfExtreme(loopQueueL, loopQueueR, maxLoopBuffer, targetLoopBuffer);
                    }

                    if (outAudioClient == null || outRenderClient == null)
                    {
                        // No Virtual Mic selected: meter + stream Live Audio into SharedMemoryRingBuffer for APO!
                        int avail = loopQueueL.Count;
                        if (avail > 0)
                        {
                            float p = 0f;
                            float liveVol = LiveVolume;
                            float[] interleaved = (SharedMicRing != null && SharedMicRing.IsInitialized && EnableLiveAudio)
                                ? new float[avail * 2]
                                : null;

                            for (int i = 0; i < avail; i++)
                            {
                                float l = ClampFloat(loopQueueL.Dequeue() * liveVol);
                                float r = ClampFloat(loopQueueR.Dequeue() * liveVol);
                                if (interleaved != null)
                                {
                                    interleaved[i * 2] = l;
                                    interleaved[i * 2 + 1] = r;
                                }
                                float m = Math.Max(Math.Abs(l), Math.Abs(r));
                                if (m > p) p = m;
                            }
                            if (interleaved != null)
                                SharedMicRing.WriteFloatFrames(interleaved, avail);
                            if (p > 0f && LevelChanged != null) LevelChanged(Math.Min(1.0f, p));
                        }
                        Thread.Sleep(10);
                        continue;
                    }

                    // C. Keep WASAPI render buffer padded to ~30ms (hardware-clock-driven, zero drops!)
                    uint padding;
                    int padHr = outAudioClient.GetCurrentPadding(out padding);
                    if (padHr < 0) Marshal.ThrowExceptionForHR(padHr);

                    if (padding < targetRenderPadding)
                    {
                        uint space = outBufferFrames - padding;
                        uint needed = targetRenderPadding - padding;
                        uint toWrite = Math.Min(space, Math.Min(needed, (uint)chunkFrames));

                        if (toWrite >= minRenderWrite)
                        {
                            int n = (int)toWrite;

                            if (!micPrimed && (usingWasapiMic || hWaveIn != IntPtr.Zero))
                            {
                                if (micQueueL.Count >= targetMicBuffer)
                                    micPrimed = true;
                            }
                            if (EnableLiveAudio && !loopPrimed)
                            {
                                if (loopQueueL.Count >= targetLoopBuffer)
                                    loopPrimed = true;
                            }

                            float[] micL = new float[n];
                            float[] micR = new float[n];
                            if (micPrimed && micQueueL.Count >= Math.Max(16, n / 2))
                            {
                                int consume = n;
                                if (micQueueL.Count > highMicThreshold && n > 16) consume = n + 1;
                                else if (micQueueL.Count < lowMicThreshold && n > 64) consume = n - 1;
                                consume = Math.Min(consume, micQueueL.Count);
                                DequeueResampledChunk(micQueueL, micQueueR, consume, micL, micR, n);
                                lastMicL = micL[n - 1];
                                lastMicR = micR[n - 1];
                            }
                            else
                            {
                                for (int f = 0; f < n; f++)
                                {
                                    lastMicL *= 0.9f;
                                    lastMicR *= 0.9f;
                                    micL[f] = lastMicL;
                                    micR[f] = lastMicR;
                                }
                                if (micQueueL.Count == 0)
                                    micPrimed = false;
                            }

                            float[] loopL = new float[n];
                            float[] loopR = new float[n];
                            if (EnableLiveAudio && loopPrimed && loopQueueL.Count >= n)
                            {
                                int consume = n;
                                if (loopQueueL.Count > highLoopThreshold && n > 16) consume = n + 1;
                                else if (loopQueueL.Count < lowLoopThreshold && n > 64) consume = n - 1;
                                consume = Math.Min(consume, loopQueueL.Count);
                                DequeueResampledChunk(loopQueueL, loopQueueR, consume, loopL, loopR, n);
                                lastLoopL = loopL[n - 1];
                                lastLoopR = loopR[n - 1];
                            }
                            else if (EnableLiveAudio && loopQueueL.Count > 0)
                            {
                                int avail = Math.Min(n, loopQueueL.Count);
                                for (int f = 0; f < avail; f++)
                                {
                                    loopL[f] = loopQueueL.Dequeue();
                                    loopR[f] = loopQueueR.Dequeue();
                                    lastLoopL = loopL[f];
                                    lastLoopR = loopR[f];
                                }
                                for (int f = avail; f < n; f++)
                                {
                                    lastLoopL *= 0.88f;
                                    lastLoopR *= 0.88f;
                                    loopL[f] = lastLoopL;
                                    loopR[f] = lastLoopR;
                                }
                                loopPrimed = false;
                            }
                            else
                            {
                                for (int f = 0; f < n; f++)
                                {
                                    lastLoopL *= 0.88f;
                                    lastLoopR *= 0.88f;
                                    loopL[f] = lastLoopL;
                                    loopR[f] = lastLoopR;
                                }
                                loopPrimed = false;
                            }

                            IntPtr dataPtr;
                            int bufHr = outRenderClient.GetBuffer(toWrite, out dataPtr);
                            if (bufHr == 0 && dataPtr != IntPtr.Zero)
                            {
                                float liveVol = LiveVolume;
                                float micVol = MicVolume;

                                if (outIsFloat && outBits == 32)
                                {
                                    float[] outFloats = new float[n * outChannels];
                                    for (int f = 0; f < n; f++)
                                    {
                                        float left = ClampFloat((EnableLiveAudio ? loopL[f] * liveVol : 0f) +
                                                                (MixMicrophone ? micL[f] * micVol : 0f));
                                        float right = ClampFloat((EnableLiveAudio ? loopR[f] * liveVol : 0f) +
                                                                 (MixMicrophone ? micR[f] * micVol : 0f));

                                        float absMax = Math.Max(Math.Abs(left), Math.Abs(right));
                                        if (absMax > meterPeak) meterPeak = absMax;

                                        int dst = f * outChannels;
                                        outFloats[dst] = left;
                                        if (outChannels > 1) outFloats[dst + 1] = right;
                                    }
                                    Marshal.Copy(outFloats, 0, dataPtr, outFloats.Length);
                                }
                                else if (outBits == 16)
                                {
                                    byte[] outBytes = new byte[n * outChannels * 2];
                                    for (int f = 0; f < n; f++)
                                    {
                                        float left = ClampFloat((EnableLiveAudio ? loopL[f] * liveVol : 0f) +
                                                                (MixMicrophone ? micL[f] * micVol : 0f));
                                        float right = ClampFloat((EnableLiveAudio ? loopR[f] * liveVol : 0f) +
                                                                 (MixMicrophone ? micR[f] * micVol : 0f));

                                        float absMax = Math.Max(Math.Abs(left), Math.Abs(right));
                                        if (absMax > meterPeak) meterPeak = absMax;

                                        short sL = (short)(left * 32767f);
                                        short sR = (short)(right * 32767f);
                                        int dst = f * outChannels * 2;
                                        outBytes[dst] = (byte)(sL & 0xFF);
                                        outBytes[dst + 1] = (byte)((sL >> 8) & 0xFF);
                                        if (outChannels > 1)
                                        {
                                            outBytes[dst + 2] = (byte)(sR & 0xFF);
                                            outBytes[dst + 3] = (byte)((sR >> 8) & 0xFF);
                                        }
                                    }
                                    Marshal.Copy(outBytes, 0, dataPtr, outBytes.Length);
                                }

                                outRenderClient.ReleaseBuffer(toWrite, 0);

                                meterSamples += n;
                                if (meterSamples >= meterInterval)
                                {
                                    meterSamples = 0;
                                    if (LevelChanged != null) LevelChanged(Math.Min(1.0f, meterPeak));
                                    meterPeak = 0f;
                                }
                            }
                        }
                    }

                    Thread.Sleep(4);
                }
            }
            catch (Exception ex)
            {
                if (StatusError != null) StatusError(ex.Message);
            }
            finally
            {
                _running = false;
                if (micAudioClient != null) { try { micAudioClient.Stop(); } catch { } }
                if (loopAudioClient != null) { try { loopAudioClient.Stop(); } catch { } }
                if (outAudioClient != null) { try { outAudioClient.Stop(); } catch { } }

                if (hWaveIn != IntPtr.Zero)
                {
                    try { waveInStop(hWaveIn); waveInReset(hWaveIn); } catch { }
                    for (int i = 0; i < inPoolCount; i++)
                    {
                        if (inHdrHandles[i].IsAllocated)
                        {
                            try { waveInUnprepareHeader(hWaveIn, inHdrHandles[i].AddrOfPinnedObject(), Marshal.SizeOf(typeof(WAVEHDR))); } catch { }
                            inHdrHandles[i].Free();
                        }
                        if (inDataHandles[i].IsAllocated) inDataHandles[i].Free();
                    }
                    try { waveInClose(hWaveIn); } catch { }
                }

                if (micMixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(micMixFmtPtr);
                if (loopMixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(loopMixFmtPtr);
                if (outMixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(outMixFmtPtr);
                if (micCaptureClient != null) Marshal.ReleaseComObject(micCaptureClient);
                if (micAudioClient != null) Marshal.ReleaseComObject(micAudioClient);
                if (micDevice != null) Marshal.ReleaseComObject(micDevice);
                if (loopCaptureClient != null) Marshal.ReleaseComObject(loopCaptureClient);
                if (loopAudioClient != null) Marshal.ReleaseComObject(loopAudioClient);
                if (loopDevice != null) Marshal.ReleaseComObject(loopDevice);
                if (outRenderClient != null) Marshal.ReleaseComObject(outRenderClient);
                if (outAudioClient != null) Marshal.ReleaseComObject(outAudioClient);
                if (outDevice != null) Marshal.ReleaseComObject(outDevice);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
                if (timerPeriodSet) { try { timeEndPeriod(1); } catch { } }
            }
        }

        private static float ClampFloat(float v)
        {
            if (v > 1.0f) return 1.0f;
            if (v < -1.0f) return -1.0f;
            return v;
        }

        private static void DrainCaptureClient(
            IAudioCaptureClient client, int srcChannels, int srcBits, bool srcIsFloat,
            int srcRate, int outRate, Queue<float> dstL, Queue<float> dstR, bool enqueueZeroOnSilent)
        {
            uint packetFrames = 0;
            client.GetNextPacketSize(out packetFrames);
            while (packetFrames > 0)
            {
                IntPtr dataPtr;
                uint framesRead;
                uint flags;
                ulong devPos, qpcPos;

                int hr = client.GetBuffer(out dataPtr, out framesRead, out flags, out devPos, out qpcPos);
                if (hr < 0) break;

                try
                {
                    if (framesRead > 0)
                    {
                        bool silent = (flags & 0x2) != 0; // AUDCLNT_BUFFERFLAGS_SILENT
                        if (silent)
                        {
                            if (enqueueZeroOnSilent || dstL.Count < outRate / 50)
                            {
                                int outFrames = (srcRate == outRate)
                                    ? (int)framesRead
                                    : Math.Max(1, (int)Math.Round(framesRead * ((double)outRate / srcRate)));
                                for (int f = 0; f < outFrames; f++)
                                {
                                    dstL.Enqueue(0f);
                                    dstR.Enqueue(0f);
                                }
                            }
                        }
                        else
                        {
                            EnqueueCapturedSamples(
                                dataPtr, (int)framesRead, srcChannels, srcBits, srcIsFloat,
                                srcRate, outRate, dstL, dstR);
                        }
                    }
                }
                finally
                {
                    client.ReleaseBuffer(framesRead);
                }

                client.GetNextPacketSize(out packetFrames);
            }
        }

        private static void DequeueResampledChunk(
            Queue<float> srcL, Queue<float> srcR, int consumeCount,
            float[] dstL, float[] dstR, int dstCount)
        {
            if (consumeCount == dstCount)
            {
                for (int i = 0; i < dstCount; i++)
                {
                    dstL[i] = srcL.Dequeue();
                    dstR[i] = srcR.Dequeue();
                }
                return;
            }

            float[] tmpL = new float[consumeCount];
            float[] tmpR = new float[consumeCount];
            for (int i = 0; i < consumeCount; i++)
            {
                tmpL[i] = srcL.Dequeue();
                tmpR[i] = srcR.Dequeue();
            }

            double ratio = (double)(consumeCount - 1) / Math.Max(1, dstCount - 1);
            for (int i = 0; i < dstCount; i++)
            {
                double pos = i * ratio;
                int i0 = Math.Min(consumeCount - 1, (int)pos);
                int i1 = Math.Min(consumeCount - 1, i0 + 1);
                float frac = (float)(pos - i0);
                dstL[i] = tmpL[i0] + (tmpL[i1] - tmpL[i0]) * frac;
                dstR[i] = tmpR[i0] + (tmpR[i1] - tmpR[i0]) * frac;
            }
        }

        private static void TrimQueueIfExtreme(Queue<float> qL, Queue<float> qR, int maxFrames, int targetFrames)
        {
            if (qL.Count > maxFrames)
            {
                while (qL.Count > targetFrames)
                {
                    qL.Dequeue();
                    qR.Dequeue();
                }
            }
        }

        private static void EnqueueMono16Resampled(
            byte[] raw, int sampleCount, int srcRate, int outRate,
            Queue<float> dstL, Queue<float> dstR)
        {
            if (srcRate == outRate)
            {
                for (int s = 0; s < sampleCount; s++)
                {
                    float v = (short)(raw[s * 2] | (raw[s * 2 + 1] << 8)) / 32768f;
                    dstL.Enqueue(v);
                    dstR.Enqueue(v);
                }
                return;
            }

            double ratio = (double)srcRate / outRate;
            int outCount = Math.Max(1, (int)Math.Round(sampleCount / ratio));
            for (int i = 0; i < outCount; i++)
            {
                double srcPos = i * ratio;
                int i0 = Math.Min(sampleCount - 1, (int)srcPos);
                int i1 = Math.Min(sampleCount - 1, i0 + 1);
                float frac = (float)(srcPos - i0);
                float s0 = (short)(raw[i0 * 2] | (raw[i0 * 2 + 1] << 8)) / 32768f;
                float s1 = (short)(raw[i1 * 2] | (raw[i1 * 2 + 1] << 8)) / 32768f;
                float v = s0 + (s1 - s0) * frac;
                dstL.Enqueue(v);
                dstR.Enqueue(v);
            }
        }

        private static void EnqueueCapturedSamples(
            IntPtr dataPtr, int framesRead, int srcChannels, int srcBits, bool srcIsFloat,
            int srcRate, int outRate, Queue<float> dstL, Queue<float> dstR)
        {
            int frameBytes = srcChannels * (srcBits / 8);
            byte[] raw = new byte[framesRead * frameBytes];
            Marshal.Copy(dataPtr, raw, 0, raw.Length);

            if (srcRate == outRate)
            {
                for (int f = 0; f < framesRead; f++)
                {
                    float l, r;
                    ReadFrame(raw, f * frameBytes, srcChannels, srcBits, srcIsFloat, out l, out r);
                    dstL.Enqueue(l);
                    dstR.Enqueue(r);
                }
                return;
            }

            double ratio = (double)srcRate / outRate;
            int outCount = Math.Max(1, (int)Math.Round(framesRead / ratio));
            for (int i = 0; i < outCount; i++)
            {
                double srcPos = i * ratio;
                int i0 = Math.Min(framesRead - 1, (int)srcPos);
                int i1 = Math.Min(framesRead - 1, i0 + 1);
                float frac = (float)(srcPos - i0);
                float l0, r0, l1, r1;
                ReadFrame(raw, i0 * frameBytes, srcChannels, srcBits, srcIsFloat, out l0, out r0);
                ReadFrame(raw, i1 * frameBytes, srcChannels, srcBits, srcIsFloat, out l1, out r1);
                dstL.Enqueue(l0 + (l1 - l0) * frac);
                dstR.Enqueue(r0 + (r1 - r0) * frac);
            }
        }

        private static void ReadFrame(byte[] raw, int offset, int channels, int bits, bool isFloat, out float left, out float right)
        {
            left = 0f;
            right = 0f;
            int bytesPerSample = bits / 8;

            if (isFloat && bits == 32)
            {
                left = BitConverter.ToSingle(raw, offset);
                right = (channels > 1) ? BitConverter.ToSingle(raw, offset + bytesPerSample) : left;
            }
            else if (bits == 16)
            {
                left = BitConverter.ToInt16(raw, offset) / 32768f;
                right = (channels > 1) ? BitConverter.ToInt16(raw, offset + bytesPerSample) / 32768f : left;
            }
            else if (bits == 24)
            {
                left = ReadInt24(raw, offset) / 8388608f;
                right = (channels > 1) ? ReadInt24(raw, offset + bytesPerSample) / 8388608f : left;
            }
            else if (bits == 32)
            {
                left = BitConverter.ToInt32(raw, offset) / 2147483648f;
                right = (channels > 1) ? BitConverter.ToInt32(raw, offset + bytesPerSample) / 2147483648f : left;
            }
        }

        private static int ReadInt24(byte[] raw, int offset)
        {
            int v = raw[offset] | (raw[offset + 1] << 8) | (raw[offset + 2] << 16);
            if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
            return v;
        }

        private static void ParseMixFormat(IntPtr mixFmtPtr, out int sampleRate, out int channels, out int bits, out bool isFloat)
        {
            WAVEFORMATEX mixFmt = (WAVEFORMATEX)Marshal.PtrToStructure(mixFmtPtr, typeof(WAVEFORMATEX));
            sampleRate = (int)mixFmt.nSamplesPerSec;
            channels = mixFmt.nChannels;
            bits = mixFmt.wBitsPerSample;
            isFloat = (mixFmt.wFormatTag == 3);

            if (mixFmt.wFormatTag == 0xFFFE && mixFmt.cbSize >= 22)
            {
                byte[] guidBytes = new byte[16];
                Marshal.Copy(new IntPtr(mixFmtPtr.ToInt64() + 24), guidBytes, 0, 16);
                Guid subFormat = new Guid(guidBytes);
                Guid subtypeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
                isFloat = (subFormat == subtypeFloat);
            }
        }

        private static IntPtr OpenWaveInWithFallback(int deviceId, ref int sampleRate, out int lastError)
        {
            int[] rates = (sampleRate == 48000) ? new int[] { 48000, 44100 } : new int[] { sampleRate, 48000, 44100 };
            lastError = 0;
            for (int i = 0; i < rates.Length; i++)
            {
                int r = rates[i];
                WAVEFORMATEX fmt = new WAVEFORMATEX
                {
                    wFormatTag = 1,
                    nChannels = 1,
                    nSamplesPerSec = (uint)r,
                    wBitsPerSample = 16,
                    nBlockAlign = 2,
                    nAvgBytesPerSec = (uint)(r * 2),
                    cbSize = 0
                };
                IntPtr h;
                lastError = waveInOpen(out h, deviceId, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
                if (lastError == 0)
                {
                    sampleRate = r;
                    return h;
                }
            }
            return IntPtr.Zero;
        }

        private static IMMDevice ResolveEndpointByWaveOutName(IMMDeviceEnumerator enumerator, int dataFlow, int waveOutId)
        {
            if (waveOutId >= 0)
            {
                string targetName = GetWaveOutDeviceName(waveOutId);
                IMMDevice matched = MatchEndpointByPrefix(enumerator, dataFlow, targetName);
                if (matched != null) return matched;
            }
            IMMDevice defDev;
            int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, 0, out defDev);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            return defDev;
        }

        private static IMMDevice ResolveEndpointByWaveInName(IMMDeviceEnumerator enumerator, int waveInId)
        {
            if (waveInId >= 0)
            {
                string targetName = GetWaveInDeviceName(waveInId);
                IMMDevice matched = MatchEndpointByPrefix(enumerator, 1, targetName);
                if (matched != null) return matched;
            }
            IMMDevice defDev;
            int hr = enumerator.GetDefaultAudioEndpoint(1, 0, out defDev);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            return defDev;
        }

        private static IMMDevice MatchEndpointByPrefix(IMMDeviceEnumerator enumerator, int dataFlow, string targetName)
        {
            if (string.IsNullOrEmpty(targetName)) return null;
            int prefixLen = Math.Min(targetName.Length, 24);
            string longPrefix = targetName.Substring(0, prefixLen);
            string shortPrefix = targetName.Length > 14 ? targetName.Substring(0, 14) : targetName;

            IMMDeviceCollection col;
            if (enumerator.EnumAudioEndpoints(dataFlow, 1, out col) == 0 && col != null)
            {
                try
                {
                    int count;
                    col.GetCount(out count);
                    for (int pass = 0; pass < 2; pass++)
                    {
                        string prefix = (pass == 0) ? longPrefix : shortPrefix;
                        for (int i = 0; i < count; i++)
                        {
                            IMMDevice cand;
                            if (col.Item(i, out cand) == 0 && cand != null)
                            {
                                string fname = GetDeviceFriendlyName(cand);
                                if (!string.IsNullOrEmpty(fname) && fname.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                    return cand;
                                Marshal.ReleaseComObject(cand);
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(col);
                }
            }
            return null;
        }

        private static string GetDeviceFriendlyName(IMMDevice dev)
        {
            IPropertyStore ps = null;
            try
            {
                if (dev.OpenPropertyStore(0, out ps) == 0 && ps != null)
                {
                    PROPERTYKEY key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
                    PROPVARIANT pv;
                    if (ps.GetValue(ref key, out pv) == 0 && pv.p1 != IntPtr.Zero)
                    {
                        string name = Marshal.PtrToStringUni(pv.p1);
                        PropVariantClear(ref pv);
                        return name;
                    }
                }
            }
            catch { }
            finally
            {
                if (ps != null) Marshal.ReleaseComObject(ps);
            }
            return string.Empty;
        }

        private static string GetWaveOutDeviceName(int deviceId)
        {
            if (deviceId < 0) return string.Empty;
            WAVEOUTCAPS caps = new WAVEOUTCAPS();
            if (waveOutGetDevCaps((IntPtr)deviceId, ref caps, Marshal.SizeOf(typeof(WAVEOUTCAPS))) == 0)
                return caps.szPname ?? string.Empty;
            return string.Empty;
        }

        private static string GetWaveInDeviceName(int deviceId)
        {
            if (deviceId < 0) return string.Empty;
            WAVEINCAPS caps = new WAVEINCAPS();
            if (waveInGetDevCaps((IntPtr)deviceId, ref caps, Marshal.SizeOf(typeof(WAVEINCAPS))) == 0)
                return caps.szPname ?? string.Empty;
            return string.Empty;
        }

        public void Dispose()
        {
            Stop();
        }

        private const uint WHDR_DONE = 0x00000001;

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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct WAVEINCAPS
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt, r1, r2, r3;
            public IntPtr p1, p2;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);
        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        [DllImport("winmm.dll", CharSet = CharSet.Auto)]
        private static extern int waveOutGetDevCaps(IntPtr uDeviceID, ref WAVEOUTCAPS pwoc, int cbwoc);

        [DllImport("winmm.dll", CharSet = CharSet.Auto)]
        private static extern int waveInGetDevCaps(IntPtr uDeviceID, ref WAVEINCAPS pwic, int cbwic);
        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr phwi, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, int fdwOpen);
        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int pcDevices);
            [PreserveSig] int Item(int nDevice, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out int pdwState);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int cProps);
            [PreserveSig] int GetAt(int iProp, out PROPERTYKEY pkey);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int ShareMode, int StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
            [PreserveSig] int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            [PreserveSig] int ReleaseBuffer(uint NumFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioRenderClient
        {
            [PreserveSig] int GetBuffer(uint NumFramesRequested, out IntPtr ppData);
            [PreserveSig] int ReleaseBuffer(uint NumFramesWritten, uint dwFlags);
        }
    }
}
