using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundpadApp
{
    /// <summary>
    /// Lock-free Single-Producer Single-Consumer (SPSC) 32-bit float stereo ring buffer
    /// backed by Windows Shared Memory (CreateFileMapping / MapViewOfFile) for APO IPC.
    /// </summary>
    public sealed class SharedMemoryRingBuffer : IDisposable
    {
        public const uint MagicValue = 0x53504150; // "SPAP"
        public const uint FormatVersion = 1;
        public const int TargetSampleRate = 48000;
        public const int TargetChannels = 2;
        public const int CapacityFrames = 48000; // 1 second @ 48kHz

        // Header layout (64 bytes, cache-line aligned)
        private const int OffMagic = 0;          // uint32
        private const int OffVersion = 4;        // uint32
        private const int OffSampleRate = 8;     // int32
        private const int OffChannels = 12;      // int32
        private const int OffCapacity = 16;      // int32 (frames)
        private const int OffWriteIndex = 20;    // int32 (frames, monotonic)
        private const int OffReadIndex = 24;     // int32 (frames, monotonic)
        private const int OffBlockVoice = 28;    // int32 (0 or 1)
        private const int OffActive = 32;        // int32 (0 or 1)
        private const int HeaderBytes = 64;

        private IntPtr _hMap = IntPtr.Zero;
        private IntPtr _pView = IntPtr.Zero;
        private readonly int _totalBytes;
        private readonly object _writeLock = new object();
        private bool _disposed;

        public bool IsInitialized { get { return _pView != IntPtr.Zero; } }

        public SharedMemoryRingBuffer()
        {
            _totalBytes = HeaderBytes + (CapacityFrames * TargetChannels * sizeof(float));
            OpenOrCreate();
        }

        private void OpenOrCreate()
        {
            IntPtr pSecDesc = IntPtr.Zero;
            IntPtr pSecAttr = IntPtr.Zero;
            GCHandle saHandle = new GCHandle();

            try
            {
                // Allow audiodg.exe (LOCAL SERVICE) to open Global\SoundpadApoSharedMem
                pSecDesc = Marshal.AllocHGlobal(64);
                if (InitializeSecurityDescriptor(pSecDesc, 1) &&
                    SetSecurityDescriptorDacl(pSecDesc, true, IntPtr.Zero, false))
                {
                    SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES
                    {
                        nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                        lpSecurityDescriptor = pSecDesc,
                        bInheritHandle = false
                    };
                    saHandle = GCHandle.Alloc(sa, GCHandleType.Pinned);
                    pSecAttr = saHandle.AddrOfPinnedObject();
                }

                // Try Global\ first (for Session 0 audiodg.exe APO), fall back to Local\ if non-admin
                string[] names = new string[] { @"Global\SoundpadApoSharedMem", @"Local\SoundpadApoSharedMem" };
                for (int i = 0; i < names.Length; i++)
                {
                    _hMap = CreateFileMapping(
                        new IntPtr(-1), pSecAttr, PAGE_READWRITE,
                        0, (uint)_totalBytes, names[i]);
                    if (_hMap != IntPtr.Zero)
                    {
                        _pView = MapViewOfFile(_hMap, FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)_totalBytes);
                        if (_pView != IntPtr.Zero)
                        {
                            InitializeHeader();
                            return;
                        }
                        CloseHandle(_hMap);
                        _hMap = IntPtr.Zero;
                    }
                }
            }
            finally
            {
                if (saHandle.IsAllocated) saHandle.Free();
                if (pSecDesc != IntPtr.Zero) Marshal.FreeHGlobal(pSecDesc);
            }
        }

        private void InitializeHeader()
        {
            if (_pView == IntPtr.Zero) return;
            Marshal.WriteInt32(_pView, OffMagic, unchecked((int)MagicValue));
            Marshal.WriteInt32(_pView, OffVersion, unchecked((int)FormatVersion));
            Marshal.WriteInt32(_pView, OffSampleRate, TargetSampleRate);
            Marshal.WriteInt32(_pView, OffChannels, TargetChannels);
            Marshal.WriteInt32(_pView, OffCapacity, CapacityFrames);
            Marshal.WriteInt32(_pView, OffWriteIndex, 0);
            Marshal.WriteInt32(_pView, OffReadIndex, 0);
            Marshal.WriteInt32(_pView, OffBlockVoice, 0);
            Marshal.WriteInt32(_pView, OffActive, 1);
            Thread.MemoryBarrier();
        }

        public void SetBlockVoice(bool block)
        {
            if (_pView == IntPtr.Zero) return;
            Marshal.WriteInt32(_pView, OffBlockVoice, block ? 1 : 0);
            Thread.MemoryBarrier();
        }

        public void Clear()
        {
            if (_pView == IntPtr.Zero) return;
            lock (_writeLock)
            {
                int readIdx = Marshal.ReadInt32(_pView, OffReadIndex);
                Marshal.WriteInt32(_pView, OffWriteIndex, readIdx);
                Thread.MemoryBarrier();
            }
        }

        /// <summary>
        /// Resamples 16-bit PCM (mono or stereo) to 48kHz stereo 32-bit float and pushes into the ring buffer.
        /// </summary>
        public void WritePcm16(byte[] pcm16, int sampleRate, int channels)
        {
            if (_pView == IntPtr.Zero || pcm16 == null || pcm16.Length < 2 || sampleRate <= 0 || channels <= 0)
                return;

            int srcFrames = pcm16.Length / (channels * 2);
            if (srcFrames <= 0) return;

            double ratio = (double)sampleRate / TargetSampleRate;
            int dstFrames = (sampleRate == TargetSampleRate)
                ? srcFrames
                : Math.Max(1, (int)Math.Round(srcFrames / ratio));

            float[] interleaved = new float[dstFrames * TargetChannels];
            for (int i = 0; i < dstFrames; i++)
            {
                double srcPos = (sampleRate == TargetSampleRate) ? i : (i * ratio);
                int i0 = Math.Min(srcFrames - 1, (int)srcPos);
                int i1 = Math.Min(srcFrames - 1, i0 + 1);
                float frac = (float)(srcPos - i0);

                float l0 = ReadSample16(pcm16, i0, 0, channels);
                float l1 = ReadSample16(pcm16, i1, 0, channels);
                float r0 = (channels > 1) ? ReadSample16(pcm16, i0, 1, channels) : l0;
                float r1 = (channels > 1) ? ReadSample16(pcm16, i1, 1, channels) : l1;

                interleaved[i * 2] = l0 + (l1 - l0) * frac;
                interleaved[i * 2 + 1] = r0 + (r1 - r0) * frac;
            }

            WriteFloatFrames(interleaved, dstFrames);
        }

        public void WriteFloatFrames(float[] interleavedStereo, int frameCount)
        {
            if (_pView == IntPtr.Zero || interleavedStereo == null || frameCount <= 0)
                return;

            lock (_writeLock)
            {
                int writeIdx = Marshal.ReadInt32(_pView, OffWriteIndex);
                int readIdx = Marshal.ReadInt32(_pView, OffReadIndex);
                Thread.MemoryBarrier();

                int used = writeIdx - readIdx;
                if (used < 0 || used > CapacityFrames)
                {
                    writeIdx = readIdx;
                    used = 0;
                }

                int free = CapacityFrames - used;
                int toWrite = Math.Min(frameCount, free);
                if (toWrite <= 0) return;

                int pos = writeIdx % CapacityFrames;
                int firstPart = Math.Min(toWrite, CapacityFrames - pos);
                int secondPart = toWrite - firstPart;

                IntPtr dataBase = new IntPtr(_pView.ToInt64() + HeaderBytes);
                if (firstPart > 0)
                {
                    IntPtr dst1 = new IntPtr(dataBase.ToInt64() + (long)pos * TargetChannels * sizeof(float));
                    Marshal.Copy(interleavedStereo, 0, dst1, firstPart * TargetChannels);
                }
                if (secondPart > 0)
                {
                    Marshal.Copy(interleavedStereo, firstPart * TargetChannels, dataBase, secondPart * TargetChannels);
                }

                Thread.MemoryBarrier();
                Marshal.WriteInt32(_pView, OffWriteIndex, writeIdx + toWrite);
            }
        }

        private static float ReadSample16(byte[] buf, int frame, int ch, int channels)
        {
            int idx = (frame * channels + ch) * 2;
            short s = (short)(buf[idx] | (buf[idx + 1] << 8));
            return s / 32768f;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_pView != IntPtr.Zero)
            {
                try
                {
                    Marshal.WriteInt32(_pView, OffActive, 0);
                    Marshal.WriteInt32(_pView, OffBlockVoice, 0);
                }
                catch { }
                UnmapViewOfFile(_pView);
                _pView = IntPtr.Zero;
            }
            if (_hMap != IntPtr.Zero)
            {
                CloseHandle(_hMap);
                _hMap = IntPtr.Zero;
            }
        }

        private const uint PAGE_READWRITE = 0x04;
        private const uint FILE_MAP_ALL_ACCESS = 0x000F001F;

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bInheritHandle;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InitializeSecurityDescriptor(IntPtr pSecurityDescriptor, uint dwRevision);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetSecurityDescriptorDacl(
            IntPtr pSecurityDescriptor,
            [MarshalAs(UnmanagedType.Bool)] bool bDaclPresent,
            IntPtr pDacl,
            [MarshalAs(UnmanagedType.Bool)] bool bDaclDefaulted);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileMapping(
            IntPtr hFile, IntPtr lpAttributes, uint flProtect,
            uint dwMaximumSizeHigh, uint dwMaximumSizeLow, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(
            IntPtr hFileMappingObject, uint dwDesiredAccess,
            uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
