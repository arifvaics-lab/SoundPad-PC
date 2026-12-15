using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SoundpadApp
{
    public class DecodedAudio
    {
        public byte[] PcmData;
        public int SampleRate;
        public int Channels;
        public int BitsPerSample;
        public TimeSpan Duration;
    }

    public static class AudioDecoder
    {
        private static bool _mfInitialized;
        private static readonly object _mfLock = new object();

        public static DecodedAudio DecodeFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("Audio file not found.", filePath);

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".wav")
            {
                DecodedAudio wav = TryDecodePcmWav(filePath);
                if (wav != null) return wav;
            }

            return DecodeWithMediaFoundation(filePath);
        }

        public static TimeSpan GetDuration(string filePath)
        {
            try
            {
                DecodedAudio audio = DecodeFile(filePath);
                return audio.Duration;
            }
            catch
            {
                return TimeSpan.Zero;
            }
        }

        private static DecodedAudio TryDecodePcmWav(string filePath)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (BinaryReader br = new BinaryReader(fs))
                {
                    if (fs.Length < 44) return null;
                    string riff = new string(br.ReadChars(4));
                    if (riff != "RIFF") return null;
                    br.ReadInt32(); // file size
                    string wave = new string(br.ReadChars(4));
                    if (wave != "WAVE") return null;

                    int audioFormat = 0;
                    int channels = 0;
                    int sampleRate = 0;
                    int bitsPerSample = 0;
                    byte[] pcmData = null;

                    while (fs.Position + 8 <= fs.Length)
                    {
                        string chunkId = new string(br.ReadChars(4));
                        int chunkSize = br.ReadInt32();
                        if (chunkSize < 0 || fs.Position + chunkSize > fs.Length) break;

                        if (chunkId == "fmt ")
                        {
                            long fmtStart = fs.Position;
                            audioFormat = br.ReadInt16();
                            channels = br.ReadInt16();
                            sampleRate = br.ReadInt32();
                            br.ReadInt32(); // byteRate
                            br.ReadInt16(); // blockAlign
                            bitsPerSample = br.ReadInt16();
                            fs.Position = fmtStart + chunkSize;
                        }
                        else if (chunkId == "data")
                        {
                            pcmData = br.ReadBytes(chunkSize);
                        }
                        else
                        {
                            fs.Position += chunkSize;
                        }

                        // Chunks are word-aligned
                        if ((chunkSize & 1) == 1 && fs.Position < fs.Length)
                            fs.Position++;
                    }

                    // Only handle uncompressed PCM (1) directly
                    if (audioFormat == 1 && pcmData != null && sampleRate > 0 && channels > 0 && (bitsPerSample == 8 || bitsPerSample == 16))
                    {
                        if (bitsPerSample == 8)
                        {
                            pcmData = Convert8BitTo16Bit(pcmData);
                            bitsPerSample = 16;
                        }

                        int bytesPerSec = sampleRate * channels * (bitsPerSample / 8);
                        double secs = bytesPerSec > 0 ? (double)pcmData.Length / bytesPerSec : 0;
                        return new DecodedAudio
                        {
                            PcmData = pcmData,
                            SampleRate = sampleRate,
                            Channels = channels,
                            BitsPerSample = bitsPerSample,
                            Duration = TimeSpan.FromSeconds(secs)
                        };
                    }
                }
            }
            catch
            {
                // Fall back to Media Foundation
            }
            return null;
        }

        private static byte[] Convert8BitTo16Bit(byte[] src)
        {
            byte[] dst = new byte[src.Length * 2];
            for (int i = 0; i < src.Length; i++)
            {
                short s = (short)((src[i] - 128) << 8);
                dst[i * 2] = (byte)(s & 0xFF);
                dst[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            return dst;
        }

        private static void EnsureMfInitialized()
        {
            lock (_mfLock)
            {
                if (!_mfInitialized)
                {
                    int hr = MFStartup(0x00020070, 0);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    _mfInitialized = true;
                }
            }
        }

        private static DecodedAudio DecodeWithMediaFoundation(string filePath)
        {
            EnsureMfInitialized();

            IMFSourceReader reader = null;
            IMFMediaType targetType = null;
            IMFMediaType actualType = null;

            try
            {
                int hr = MFCreateSourceReaderFromURL(filePath, IntPtr.Zero, out reader);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                // Select only the first audio stream
                reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, false);
                reader.SetStreamSelection(MF_SOURCE_READER_FIRST_AUDIO_STREAM, true);

                hr = MFCreateMediaType(out targetType);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                targetType.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
                targetType.SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
                targetType.SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                targetType.SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2);
                targetType.SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, 44100);

                hr = reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, IntPtr.Zero, targetType);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                hr = reader.GetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, out actualType);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                uint channels = 2;
                uint sampleRate = 44100;
                uint bits = 16;
                actualType.GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, out channels);
                actualType.GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, out sampleRate);
                actualType.GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, out bits);

                using (MemoryStream ms = new MemoryStream())
                {
                    while (true)
                    {
                        uint actualStreamIndex;
                        uint flags;
                        long timestamp;
                        IMFSample sample;

                        hr = reader.ReadSample(
                            MF_SOURCE_READER_FIRST_AUDIO_STREAM,
                            0,
                            out actualStreamIndex,
                            out flags,
                            out timestamp,
                            out sample);

                        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                        if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                        {
                            if (sample != null) Marshal.ReleaseComObject(sample);
                            break;
                        }

                        if (sample != null)
                        {
                            IMFMediaBuffer buffer = null;
                            try
                            {
                                hr = sample.ConvertToContiguousBuffer(out buffer);
                                if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                                IntPtr dataPtr;
                                uint maxLen;
                                uint curLen;
                                hr = buffer.Lock(out dataPtr, out maxLen, out curLen);
                                if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                                try
                                {
                                    if (curLen > 0)
                                    {
                                        byte[] chunk = new byte[curLen];
                                        Marshal.Copy(dataPtr, chunk, 0, (int)curLen);
                                        ms.Write(chunk, 0, (int)curLen);
                                    }
                                }
                                finally
                                {
                                    buffer.Unlock();
                                }
                            }
                            finally
                            {
                                if (buffer != null) Marshal.ReleaseComObject(buffer);
                                Marshal.ReleaseComObject(sample);
                            }
                        }
                    }

                    byte[] pcm = ms.ToArray();
                    int bytesPerSec = (int)(sampleRate * channels * (bits / 8));
                    double secs = bytesPerSec > 0 ? (double)pcm.Length / bytesPerSec : 0;

                    return new DecodedAudio
                    {
                        PcmData = pcm,
                        SampleRate = (int)sampleRate,
                        Channels = (int)channels,
                        BitsPerSample = (int)bits,
                        Duration = TimeSpan.FromSeconds(secs)
                    };
                }
            }
            finally
            {
                if (actualType != null) Marshal.ReleaseComObject(actualType);
                if (targetType != null) Marshal.ReleaseComObject(targetType);
                if (reader != null) Marshal.ReleaseComObject(reader);
            }
        }

        private const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
        private const uint MF_SOURCE_READER_FIRST_AUDIO_STREAM = 0xFFFFFFFD;
        private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;

        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        private static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        private static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

        private static readonly Guid MFMediaType_Audio = new Guid("73647561-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFAudioFormat_PCM = new Guid("00000001-0000-0010-8000-00aa00389b71");

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFStartup(int version, int dwFlags);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

        [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int MFCreateSourceReaderFromURL(string pwszURL, IntPtr pAttributes, out IMFSourceReader ppSourceReader);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
        private interface IMFAttributes
        {
            int GetItem(ref Guid guidKey, IntPtr pValue);
            int GetItemType(ref Guid guidKey, out int pType);
            int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            int GetUINT32(ref Guid guidKey, out uint punValue);
            int GetUINT64(ref Guid guidKey, out ulong punValue);
            int GetDouble(ref Guid guidKey, out double pfValue);
            int GetGUID(ref Guid guidKey, out Guid pguidValue);
            int GetStringLength(ref Guid guidKey, out uint pcchLength);
            int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            int SetItem(ref Guid guidKey, IntPtr Value);
            int DeleteItem(ref Guid guidKey);
            int DeleteAllItems();
            int SetUINT32(ref Guid guidKey, uint unValue);
            int SetUINT64(ref Guid guidKey, ulong unValue);
            int SetDouble(ref Guid guidKey, double fValue);
            int SetGUID(ref Guid guidKey, ref Guid guidValue);
            int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            int LockStore();
            int UnlockStore();
            int GetCount(out uint pcItems);
            int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            int CopyAllItems(IMFAttributes pDest);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
        private interface IMFMediaType : IMFAttributes
        {
            new int GetItem(ref Guid guidKey, IntPtr pValue);
            new int GetItemType(ref Guid guidKey, out int pType);
            new int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            new int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            new int GetUINT32(ref Guid guidKey, out uint punValue);
            new int GetUINT64(ref Guid guidKey, out ulong punValue);
            new int GetDouble(ref Guid guidKey, out double pfValue);
            new int GetGUID(ref Guid guidKey, out Guid pguidValue);
            new int GetStringLength(ref Guid guidKey, out uint pcchLength);
            new int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            new int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            new int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            new int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            new int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            new int SetItem(ref Guid guidKey, IntPtr Value);
            new int DeleteItem(ref Guid guidKey);
            new int DeleteAllItems();
            new int SetUINT32(ref Guid guidKey, uint unValue);
            new int SetUINT64(ref Guid guidKey, ulong unValue);
            new int SetDouble(ref Guid guidKey, double fValue);
            new int SetGUID(ref Guid guidKey, ref Guid guidValue);
            new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            new int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            new int LockStore();
            new int UnlockStore();
            new int GetCount(out uint pcItems);
            new int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            new int CopyAllItems(IMFAttributes pDest);

            int GetMajorType(out Guid pguidMajorType);
            int IsCompressedFormat(out bool pfCompressed);
            int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
            int GetRepresentation(Guid guidRepresentation, out IntPtr ppvRepresentation);
            int FreeRepresentation(Guid guidRepresentation, IntPtr pvRepresentation);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
        private interface IMFSourceReader
        {
            int GetStreamSelection(uint dwStreamIndex, out bool pfSelected);
            int SetStreamSelection(uint dwStreamIndex, bool fSelected);
            int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFMediaType ppMediaType);
            int GetCurrentMediaType(uint dwStreamIndex, out IMFMediaType ppMediaType);
            int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, IMFMediaType pMediaType);
            int SetCurrentPosition(ref Guid guidTimeFormat, IntPtr varPosition);
            int ReadSample(uint dwStreamIndex, uint dwControlFlags, out uint pdwActualStreamIndex, out uint pdwStreamFlags, out long pllTimestamp, out IMFSample ppSample);
            int Flush(uint dwStreamIndex);
            int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
            int GetPresentationAttribute(uint dwStreamIndex, ref Guid guidAttribute, IntPtr pvarAttribute);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
        private interface IMFSample : IMFAttributes
        {
            new int GetItem(ref Guid guidKey, IntPtr pValue);
            new int GetItemType(ref Guid guidKey, out int pType);
            new int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            new int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            new int GetUINT32(ref Guid guidKey, out uint punValue);
            new int GetUINT64(ref Guid guidKey, out ulong punValue);
            new int GetDouble(ref Guid guidKey, out double pfValue);
            new int GetGUID(ref Guid guidKey, out Guid pguidValue);
            new int GetStringLength(ref Guid guidKey, out uint pcchLength);
            new int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            new int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            new int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            new int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            new int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            new int SetItem(ref Guid guidKey, IntPtr Value);
            new int DeleteItem(ref Guid guidKey);
            new int DeleteAllItems();
            new int SetUINT32(ref Guid guidKey, uint unValue);
            new int SetUINT64(ref Guid guidKey, ulong unValue);
            new int SetDouble(ref Guid guidKey, double fValue);
            new int SetGUID(ref Guid guidKey, ref Guid guidValue);
            new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            new int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            new int LockStore();
            new int UnlockStore();
            new int GetCount(out uint pcItems);
            new int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            new int CopyAllItems(IMFAttributes pDest);

            int GetSampleFlags(out uint pdwSampleFlags);
            int SetSampleFlags(uint dwSampleFlags);
            int GetSampleTime(out long phnsSampleTime);
            int SetSampleTime(long hnsSampleTime);
            int GetSampleDuration(out long phnsSampleDuration);
            int SetSampleDuration(long hnsSampleDuration);
            int GetBufferCount(out uint pdwBufferCount);
            int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
            int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
            int AddBuffer(IMFMediaBuffer pBuffer);
            int RemoveBufferByIndex(uint dwIndex);
            int RemoveAllBuffers();
            int GetTotalLength(out uint pcbTotalLength);
            int CopyToBuffer(IMFMediaBuffer pBuffer);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("045fa593-8799-42b8-bc8d-8968c6453507")]
        private interface IMFMediaBuffer
        {
            int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
            int Unlock();
            int GetCurrentLength(out uint pcbCurrentLength);
            int SetCurrentLength(uint cbCurrentLength);
            int GetMaxLength(out uint pcbMaxLength);
        }
    }
}
