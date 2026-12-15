using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundpadApp
{
    public class MicRecorder : IDisposable
    {
        private volatile bool _isRecording;
        private Thread _recordThread;
        private MemoryStream _pcmStream;
        private string _outputPath;
        private int _deviceId = -1;

        public bool IsRecording { get { return _isRecording; } }

        public static List<AudioDeviceInfo> GetInputDevices()
        {
            List<AudioDeviceInfo> list = new List<AudioDeviceInfo>();
            list.Add(new AudioDeviceInfo { DeviceId = -1, Name = "Default Microphone" });
            int count = waveInGetNumDevs();
            for (int i = 0; i < count; i++)
            {
                WAVEINCAPS caps = new WAVEINCAPS();
                if (waveInGetDevCaps((IntPtr)i, ref caps, Marshal.SizeOf(typeof(WAVEINCAPS))) == 0)
                {
                    list.Add(new AudioDeviceInfo { DeviceId = i, Name = caps.szPname });
                }
            }
            return list;
        }

        public void StartRecording(int deviceId, string outputWavPath)
        {
            if (_isRecording) return;

            _deviceId = deviceId;
            _outputPath = outputWavPath;
            _pcmStream = new MemoryStream();
            _isRecording = true;

            _recordThread = new Thread(RecordLoop);
            _recordThread.IsBackground = true;
            _recordThread.Start();
        }

        public string StopRecording()
        {
            if (!_isRecording) return null;
            _isRecording = false;
            if (_recordThread != null && _recordThread.IsAlive)
            {
                _recordThread.Join(2000);
            }
            return File.Exists(_outputPath) ? _outputPath : null;
        }

        private void RecordLoop()
        {
            const int sampleRate = 44100;
            const int channels = 1;
            const int bitsPerSample = 16;
            const int bufferCount = 4;
            const int bufferSize = 8820; // 100ms chunks

            IntPtr hWaveIn = IntPtr.Zero;
            byte[][] buffers = new byte[bufferCount][];
            GCHandle[] dataHandles = new GCHandle[bufferCount];
            GCHandle[] hdrHandles = new GCHandle[bufferCount];

            try
            {
                WAVEFORMATEX fmt = new WAVEFORMATEX();
                fmt.wFormatTag = 1;
                fmt.nChannels = channels;
                fmt.nSamplesPerSec = sampleRate;
                fmt.wBitsPerSample = bitsPerSample;
                fmt.nBlockAlign = (ushort)(channels * (bitsPerSample / 8));
                fmt.nAvgBytesPerSec = (uint)(sampleRate * fmt.nBlockAlign);
                fmt.cbSize = 0;

                int res = waveInOpen(out hWaveIn, _deviceId, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
                if (res != 0)
                {
                    _isRecording = false;
                    return;
                }

                for (int i = 0; i < bufferCount; i++)
                {
                    buffers[i] = new byte[bufferSize];
                    dataHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);

                    WAVEHDR hdr = new WAVEHDR();
                    hdr.lpData = dataHandles[i].AddrOfPinnedObject();
                    hdr.dwBufferLength = bufferSize;
                    hdrHandles[i] = GCHandle.Alloc(hdr, GCHandleType.Pinned);

                    waveInPrepareHeader(hWaveIn, hdrHandles[i].AddrOfPinnedObject(), Marshal.SizeOf(typeof(WAVEHDR)));
                    waveInAddBuffer(hWaveIn, hdrHandles[i].AddrOfPinnedObject(), Marshal.SizeOf(typeof(WAVEHDR)));
                }

                waveInStart(hWaveIn);

                while (_isRecording)
                {
                    bool anyProcessed = false;
                    for (int i = 0; i < bufferCount; i++)
                    {
                        IntPtr hdrPtr = hdrHandles[i].AddrOfPinnedObject();
                        WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(hdrPtr, typeof(WAVEHDR));
                        if ((hdr.dwFlags & WHDR_DONE) != 0)
                        {
                            if (hdr.dwBytesRecorded > 0)
                            {
                                _pcmStream.Write(buffers[i], 0, (int)hdr.dwBytesRecorded);
                            }

                            hdr.dwFlags &= ~WHDR_DONE;
                            hdr.dwBytesRecorded = 0;
                            Marshal.StructureToPtr(hdr, hdrPtr, false);
                            waveInAddBuffer(hWaveIn, hdrPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                            anyProcessed = true;
                        }
                    }

                    if (!anyProcessed)
                        Thread.Sleep(15);
                }

                waveInStop(hWaveIn);
                waveInReset(hWaveIn);

                for (int i = 0; i < bufferCount; i++)
                {
                    if (hdrHandles[i].IsAllocated)
                    {
                        IntPtr hdrPtr = hdrHandles[i].AddrOfPinnedObject();
                        WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(hdrPtr, typeof(WAVEHDR));
                        if (hdr.dwBytesRecorded > 0 && (hdr.dwFlags & WHDR_DONE) != 0)
                        {
                            _pcmStream.Write(buffers[i], 0, (int)hdr.dwBytesRecorded);
                        }
                        waveInUnprepareHeader(hWaveIn, hdrPtr, Marshal.SizeOf(typeof(WAVEHDR)));
                    }
                }

                WriteWavFile(_outputPath, _pcmStream.ToArray(), sampleRate, channels, bitsPerSample);
            }
            catch
            {
                // Ignore recording errors
            }
            finally
            {
                if (hWaveIn != IntPtr.Zero)
                {
                    try { waveInClose(hWaveIn); } catch { }
                }
                for (int i = 0; i < bufferCount; i++)
                {
                    if (hdrHandles[i].IsAllocated) hdrHandles[i].Free();
                    if (dataHandles[i].IsAllocated) dataHandles[i].Free();
                }
                if (_pcmStream != null) _pcmStream.Dispose();
                _isRecording = false;
            }
        }

        public static void WriteWavFile(string path, byte[] pcmData, int sampleRate, int channels, int bitsPerSample)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (BinaryWriter bw = new BinaryWriter(fs))
            {
                int byteRate = sampleRate * channels * (bitsPerSample / 8);
                short blockAlign = (short)(channels * (bitsPerSample / 8));

                bw.Write(new char[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + pcmData.Length);
                bw.Write(new char[] { 'W', 'A', 'V', 'E' });
                bw.Write(new char[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)channels);
                bw.Write(sampleRate);
                bw.Write(byteRate);
                bw.Write(blockAlign);
                bw.Write((short)bitsPerSample);
                bw.Write(new char[] { 'd', 'a', 't', 'a' });
                bw.Write(pcmData.Length);
                bw.Write(pcmData);
            }
        }

        public void Dispose()
        {
            StopRecording();
        }

        private const uint WHDR_DONE = 0x00000001;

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

        [DllImport("winmm.dll")]
        private static extern int waveInGetNumDevs();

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
    }
}
