#include "SoundpadApo.h"
#include <new>
#include <cstring>
#include <algorithm>

static LONG g_dllRefCount = 0;

static const APO_REG_PROPERTIES g_apoRegProps =
{
    CLSID_SoundpadMicApo,
    APO_FLAG_DEFAULT,
    L"Soundpad Microphone Injector APO",
    L"Copyright (c) SoundpadApp",
    1, 0,
    1, 1,
    1, 1,
    16,
    1,
    { __uuidof(IAudioProcessingObject) }
};

SoundpadMicApo::SoundpadMicApo()
    : m_refCount(1)
    , m_hMap(nullptr)
    , m_pView(nullptr)
    , m_channels(2)
    , m_sampleRate(48000)
{
    InterlockedIncrement(&g_dllRefCount);
}

SoundpadMicApo::~SoundpadMicApo()
{
    DetachSharedMemory();
    InterlockedDecrement(&g_dllRefCount);
}

STDMETHODIMP SoundpadMicApo::QueryInterface(REFIID riid, void** ppvObject)
{
    if (!ppvObject) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IAudioProcessingObject))
    {
        *ppvObject = static_cast<IAudioProcessingObject*>(this);
        AddRef();
        return S_OK;
    }
    if (riid == __uuidof(IAudioProcessingObjectRT))
    {
        *ppvObject = static_cast<IAudioProcessingObjectRT*>(this);
        AddRef();
        return S_OK;
    }
    if (riid == __uuidof(IAudioProcessingObjectConfiguration))
    {
        *ppvObject = static_cast<IAudioProcessingObjectConfiguration*>(this);
        AddRef();
        return S_OK;
    }
    *ppvObject = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) SoundpadMicApo::AddRef()
{
    return InterlockedIncrement(&m_refCount);
}

STDMETHODIMP_(ULONG) SoundpadMicApo::Release()
{
    LONG count = InterlockedDecrement(&m_refCount);
    if (count == 0) delete this;
    return count;
}

STDMETHODIMP SoundpadMicApo::Reset()
{
    return S_OK;
}

STDMETHODIMP SoundpadMicApo::GetLatency(HNSTIME* pTime)
{
    if (!pTime) return E_POINTER;
    *pTime = 0;
    return S_OK;
}

STDMETHODIMP SoundpadMicApo::GetRegistrationProperties(APO_REG_PROPERTIES** ppRegProps)
{
    if (!ppRegProps) return E_POINTER;
    *ppRegProps = (APO_REG_PROPERTIES*)CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES));
    if (!*ppRegProps) return E_OUTOFMEMORY;
    std::memcpy(*ppRegProps, &g_apoRegProps, sizeof(APO_REG_PROPERTIES));
    return S_OK;
}

STDMETHODIMP SoundpadMicApo::Initialize(UINT32 cbDataSize, BYTE* pbyData)
{
    UNREFERENCED_PARAMETER(cbDataSize);
    UNREFERENCED_PARAMETER(pbyData);
    TryAttachSharedMemory();
    return S_OK;
}

STDMETHODIMP SoundpadMicApo::IsInputFormatSupported(
    IAudioMediaType* pOppositeFormat,
    IAudioMediaType* pRequestedInputFormat,
    IAudioMediaType** ppSupportedInputFormat)
{
    if (!pRequestedInputFormat) return E_POINTER;
    UNCOMPRESSEDAUDIOFORMAT fmt = {};
    if (SUCCEEDED(pRequestedInputFormat->GetUncompressedAudioFormat(&fmt)) &&
        fmt.guidFormatType == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT &&
        fmt.dwSamplesPerFrame >= 1)
    {
        m_channels = fmt.dwSamplesPerFrame;
        m_sampleRate = static_cast<UINT32>(fmt.fFramesPerSecond);
        if (ppSupportedInputFormat)
        {
            *ppSupportedInputFormat = pRequestedInputFormat;
            pRequestedInputFormat->AddRef();
        }
        return S_OK;
    }
    return E_INVALIDARG;
}

STDMETHODIMP SoundpadMicApo::IsOutputFormatSupported(
    IAudioMediaType* pOppositeFormat,
    IAudioMediaType* pRequestedOutputFormat,
    IAudioMediaType** ppSupportedOutputFormat)
{
    UNREFERENCED_PARAMETER(pOppositeFormat);
    if (!pRequestedOutputFormat) return E_POINTER;
    UNCOMPRESSEDAUDIOFORMAT fmt = {};
    if (SUCCEEDED(pRequestedOutputFormat->GetUncompressedAudioFormat(&fmt)) &&
        fmt.guidFormatType == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT &&
        fmt.dwSamplesPerFrame >= 1)
    {
        if (ppSupportedOutputFormat)
        {
            *ppSupportedOutputFormat = pRequestedOutputFormat;
            pRequestedOutputFormat->AddRef();
        }
        return S_OK;
    }
    return E_INVALIDARG;
}

STDMETHODIMP SoundpadMicApo::GetInputChannelCount(UINT32* pu32ChannelCount)
{
    if (!pu32ChannelCount) return E_POINTER;
    *pu32ChannelCount = m_channels;
    return S_OK;
}

STDMETHODIMP SoundpadMicApo::LockForProcess(
    UINT32 u32NumInputConnections,
    APO_CONNECTION_DESCRIPTOR** ppInputConnections,
    UINT32 u32NumOutputConnections,
    APO_CONNECTION_DESCRIPTOR** ppOutputConnections)
{
    UNREFERENCED_PARAMETER(u32NumInputConnections);
    UNREFERENCED_PARAMETER(ppInputConnections);
    UNREFERENCED_PARAMETER(u32NumOutputConnections);
    UNREFERENCED_PARAMETER(ppOutputConnections);
    TryAttachSharedMemory();
    return S_OK;
}

STDMETHODIMP SoundpadMicApo::UnlockForProcess()
{
    return S_OK;
}

STDMETHODIMP_(UINT32) SoundpadMicApo::CalcInputFrames(UINT32 u32OutputFrameCount)
{
    return u32OutputFrameCount;
}

STDMETHODIMP_(UINT32) SoundpadMicApo::CalcOutputFrames(UINT32 u32InputFrameCount)
{
    return u32InputFrameCount;
}

void SoundpadMicApo::TryAttachSharedMemory()
{
    if (m_pView) return;

    const wchar_t* names[] = { L"Global\\SoundpadApoSharedMem", L"Local\\SoundpadApoSharedMem" };
    for (int i = 0; i < 2; i++)
    {
        m_hMap = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, names[i]);
        if (m_hMap)
        {
            SIZE_T bytes = sizeof(SoundpadSharedHeader) + (SIZE_T)SPAP_CAPACITY_FRAMES * SPAP_CHANNELS * sizeof(float);
            m_pView = static_cast<BYTE*>(MapViewOfFile(m_hMap, FILE_MAP_ALL_ACCESS, 0, 0, bytes));
            if (m_pView) return;
            CloseHandle(m_hMap);
            m_hMap = nullptr;
        }
    }
}

void SoundpadMicApo::DetachSharedMemory()
{
    if (m_pView)
    {
        UnmapViewOfFile(m_pView);
        m_pView = nullptr;
    }
    if (m_hMap)
    {
        CloseHandle(m_hMap);
        m_hMap = nullptr;
    }
}

STDMETHODIMP_(void) SoundpadMicApo::APOProcess(
    UINT32 u32NumInputConnections,
    APO_CONNECTION_PROPERTY** ppInputConnections,
    UINT32 u32NumOutputConnections,
    APO_CONNECTION_PROPERTY** ppOutputConnections)
{
    if (u32NumInputConnections == 0 || u32NumOutputConnections == 0)
        return;

    APO_CONNECTION_PROPERTY* pIn = ppInputConnections[0];
    APO_CONNECTION_PROPERTY* pOut = ppOutputConnections[0];
    if (!pIn || !pOut) return;

    UINT32 frames = pIn->u32ValidFrameCount;
    float* inBuf = reinterpret_cast<float*>(pIn->pBuffer);
    float* outBuf = reinterpret_cast<float*>(pOut->pBuffer);

    pOut->u32ValidFrameCount = frames;
    pOut->u32BufferFlags = pIn->u32BufferFlags;

    if (!inBuf || !outBuf || frames == 0)
        return;

    if (!m_pView)
        TryAttachSharedMemory();

    bool blockVoice = false;
    SoundpadSharedHeader* hdr = reinterpret_cast<SoundpadSharedHeader*>(m_pView);
    float* ring = m_pView ? reinterpret_cast<float*>(m_pView + sizeof(SoundpadSharedHeader)) : nullptr;

    bool ringValid = (hdr != nullptr &&
                      hdr->magic == SPAP_MAGIC &&
                      hdr->version == SPAP_VERSION &&
                      hdr->active != 0 &&
                      hdr->capacityFrames > 0);

    if (ringValid)
    {
        blockVoice = (hdr->blockVoice != 0);
    }

    // Copy or mute physical mic signal into output buffer
    UINT32 totalSamples = frames * m_channels;
    if (blockVoice || (pIn->u32BufferFlags & BUFFER_SILENT))
    {
        std::memset(outBuf, 0, totalSamples * sizeof(float));
    }
    else if (outBuf != inBuf)
    {
        std::memcpy(outBuf, inBuf, totalSamples * sizeof(float));
    }

    // Mix soundboard frames from lock-free shared memory ring buffer
    if (ringValid && ring != nullptr)
    {
        LONG writeIdx = hdr->writeIndex;
        LONG readIdx = hdr->readIndex;
        MemoryBarrier();

        LONG avail = writeIdx - readIdx;
        if (avail > 0 && avail <= hdr->capacityFrames)
        {
            UINT32 toRead = static_cast<UINT32>((std::min<LONG>)(avail, static_cast<LONG>(frames)));
            for (UINT32 f = 0; f < toRead; f++)
            {
                LONG pos = (readIdx + static_cast<LONG>(f)) % hdr->capacityFrames;
                float sL = ring[pos * 2];
                float sR = ring[pos * 2 + 1];

                if (m_channels == 1)
                {
                    float mono = 0.5f * (sL + sR);
                    float mixed = outBuf[f] + mono;
                    outBuf[f] = (std::max)(-1.0f, (std::min)(1.0f, mixed));
                }
                else
                {
                    float mL = outBuf[f * m_channels] + sL;
                    float mR = outBuf[f * m_channels + 1] + sR;
                    outBuf[f * m_channels] = (std::max)(-1.0f, (std::min)(1.0f, mL));
                    outBuf[f * m_channels + 1] = (std::max)(-1.0f, (std::min)(1.0f, mR));
                }
            }

            MemoryBarrier();
            hdr->readIndex = readIdx + static_cast<LONG>(toRead);
            pOut->u32BufferFlags = BUFFER_VALID;
        }
    }
}

// --- COM Class Factory & DLL Exports ---

class SoundpadApoFactory : public IClassFactory
{
public:
    SoundpadApoFactory() : m_ref(1) { InterlockedIncrement(&g_dllRefCount); }
    ~SoundpadApoFactory() { InterlockedDecrement(&g_dllRefCount); }

    STDMETHOD(QueryInterface)(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IClassFactory))
        {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    STDMETHOD_(ULONG, AddRef)() override { return InterlockedIncrement(&m_ref); }
    STDMETHOD_(ULONG, Release)() override
    {
        LONG c = InterlockedDecrement(&m_ref);
        if (c == 0) delete this;
        return c;
    }

    STDMETHOD(CreateInstance)(IUnknown* pUnkOuter, REFIID riid, void** ppv) override
    {
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        SoundpadMicApo* apo = new (std::nothrow) SoundpadMicApo();
        if (!apo) return E_OUTOFMEMORY;
        HRESULT hr = apo->QueryInterface(riid, ppv);
        apo->Release();
        return hr;
    }

    STDMETHOD(LockServer)(BOOL fLock) override
    {
        if (fLock) InterlockedIncrement(&g_dllRefCount);
        else InterlockedDecrement(&g_dllRefCount);
        return S_OK;
    }

private:
    LONG m_ref;
};

static HMODULE g_hModule = nullptr;

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_hModule = hModule;
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow()
{
    return (g_dllRefCount == 0) ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    if (rclsid != CLSID_SoundpadMicApo) return CLASS_E_CLASSNOTAVAILABLE;
    SoundpadApoFactory* f = new (std::nothrow) SoundpadApoFactory();
    if (!f) return E_OUTOFMEMORY;
    HRESULT hr = f->QueryInterface(riid, ppv);
    f->Release();
    return hr;
}

STDAPI DllRegisterServer()
{
    wchar_t path[MAX_PATH] = {};
    GetModuleFileNameW(g_hModule, path, MAX_PATH);

    const wchar_t* clsidKey = L"CLSID\\{8E4A9D12-5B7C-4F31-9A2E-7C6B3D1F4091}\\InprocServer32";
    HKEY hKey = nullptr;
    if (RegCreateKeyExW(HKEY_CLASSES_ROOT, clsidKey, 0, nullptr, 0, KEY_WRITE, nullptr, &hKey, nullptr) != ERROR_SUCCESS)
        return E_FAIL;

    RegSetValueExW(hKey, nullptr, 0, REG_SZ, reinterpret_cast<const BYTE*>(path), static_cast<DWORD>((wcslen(path) + 1) * sizeof(wchar_t)));
    const wchar_t* model = L"Both";
    RegSetValueExW(hKey, L"ThreadingModel", 0, REG_SZ, reinterpret_cast<const BYTE*>(model), static_cast<DWORD>((wcslen(model) + 1) * sizeof(wchar_t)));
    RegCloseKey(hKey);
    return S_OK;
}

STDAPI DllUnregisterServer()
{
    RegDeleteTreeW(HKEY_CLASSES_ROOT, L"CLSID\\{8E4A9D12-5B7C-4F31-9A2E-7C6B3D1F4091}");
    return S_OK;
}
