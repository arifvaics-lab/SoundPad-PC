# Soundpad C++ Windows Audio APO (Phase 2)

This folder contains the C++ Windows Audio Processing Object (APO) DLL project (`SoundpadApo`) and installer script that reads 32-bit float stereo PCM from the `SoundpadApoSharedMem` shared-memory ring buffer created by `Soundpad.exe` (`src\SharedMemoryRingBuffer.cs`).

## Build Requirements
1. **Visual Studio 2022** with **Desktop development with C++**
2. **Windows 10/11 SDK** and **Windows Driver Kit (WDK)** (for `audioenginebaseapo.h`, `baseaudioprocessingobject.h`, `audiobaseprocessingobject.lib`)

## Build & Local Test-Signing Steps
1. Open `SoundpadApo.vcxproj` in Visual Studio 2022 and build **Release | x64** to produce `x64\Release\SoundpadApo.dll`.
2. Enable local test signing (requires Secure Boot disabled in BIOS):
   ```powershell
   bcdedit /set testsigning on
   ```
   Then reboot Windows.
3. Run `install_apo.ps1` as **Administrator**:
   ```powershell
   .\install_apo.ps1
   ```
4. To remove the APO later:
   ```powershell
   .\install_apo.ps1 -Uninstall
   ```
