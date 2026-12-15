#pragma once

#include <windows.h>
#include <audioenginebaseapo.h>
#include <cstdint>

// {8E4A9D12-5B7C-4F31-9A2E-7C6B3D1F4091}
static const GUID CLSID_SoundpadMicApo =
{ 0x8e4a9d12, 0x5b7c, 0x4f31, { 0x9a, 0x2e, 0x7c, 0x6b, 0x3d, 0x1f, 0x40, 0x91 } };

static const uint32_t SPAP_MAGIC = 0x53504150; // "SPAP"
static const uint32_t SPAP_VERSION = 1;
static const int32_t  SPAP_SAMPLE_RATE = 48000;
static const int32_t  SPAP_CHANNELS = 2;
static const int32_t  SPAP_CAPACITY_FRAMES = 48000;

#pragma pack(push, 1)
struct SoundpadSharedHeader
{
    uint32_t magic;
    uint32_t version;
    int32_t  sampleRate;
    int32_t  channels;
    int32_t  capacityFrames;
    volatile LONG writeIndex;
    volatile LONG readIndex;
    volatile LONG blockVoice;
    volatile LONG active;
    uint8_t  reserved[28]; // Pad to 64 bytes
};
#pragma pack(pop)

static_assert(sizeof(SoundpadSharedHeader) == 64, "Shared header must be 64 bytes");

class SoundpadMicApo
    : public IAudioProcessingObject
    , public IAudioProcessingObjectRT
    , public IAudioProcessingObjectConfiguration
{
public:
    SoundpadMicApo();
    virtual ~SoundpadMicApo();

    // IUnknown
    STDMETHOD(QueryInterface)(REFIID riid, void** ppvObject) override;
    STDMETHOD_(ULONG, AddRef)() override;
    STDMETHOD_(ULONG, Release)() override;

    // IAudioProcessingObject
    STDMETHOD(Reset)() override;
    STDMETHOD(GetLatency)(HNSTIME* pTime) override;
    STDMETHOD(GetRegistrationProperties)(APO_REG_PROPERTIES** ppRegProps) override;
    STDMETHOD(Initialize)(UINT32 cbDataSize, BYTE* pbyData) override;
    STDMETHOD(IsInputFormatSupported)(
        IAudioMediaType* pOppositeFormat,
        IAudioMediaType* pRequestedInputFormat,
        IAudioMediaType** ppSupportedInputFormat) override;
    STDMETHOD(IsOutputFormatSupported)(
        IAudioMediaType* pOppositeFormat,
        IAudioMediaType* pRequestedOutputFormat,
        IAudioMediaType** ppSupportedOutputFormat) override;
    STDMETHOD(GetInputChannelCount)(UINT32* pu32ChannelCount) override;

    // IAudioProcessingObjectConfiguration
    STDMETHOD(LockForProcess)(
        UINT32 u32NumInputConnections,
        APO_CONNECTION_DESCRIPTOR** ppInputConnections,
        UINT32 u32NumOutputConnections,
        APO_CONNECTION_DESCRIPTOR** ppOutputConnections) override;
    STDMETHOD(UnlockForProcess)() override;

    // IAudioProcessingObjectRT
    STDMETHOD_(void, APOProcess)(
        UINT32 u32NumInputConnections,
        APO_CONNECTION_PROPERTY** ppInputConnections,
        UINT32 u32NumOutputConnections,
        APO_CONNECTION_PROPERTY** ppOutputConnections) override;
    STDMETHOD_(UINT32, CalcInputFrames)(UINT32 u32OutputFrameCount) override;
    STDMETHOD_(UINT32, CalcOutputFrames)(UINT32 u32InputFrameCount) override;

private:
    void TryAttachSharedMemory();
    void DetachSharedMemory();

    LONG m_refCount;
    HANDLE m_hMap;
    BYTE* m_pView;
    UINT32 m_channels;
    UINT32 m_sampleRate;
};
