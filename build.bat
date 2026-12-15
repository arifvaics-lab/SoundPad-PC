@echo off
setlocal
set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist %CSC% (
    echo Error: C# compiler not found at %CSC%
    exit /b 1
)

echo Compiling Full Edition: Soundpad.exe...
%CSC% /nologo /target:winexe /optimize+ /out:"%~dp0Soundpad.exe" ^
    /reference:System.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Windows.Forms.dll ^
    /reference:System.Xml.dll ^
    /reference:System.IO.Compression.FileSystem.dll ^
    "%~dp0src\Program.cs" ^
    "%~dp0src\MainForm.cs" ^
    "%~dp0src\ModernControls.cs" ^
    "%~dp0src\AudioDecoder.cs" ^
    "%~dp0src\AudioEngine.cs" ^
    "%~dp0src\SharedMemoryRingBuffer.cs" ^
    "%~dp0src\LiveAudioBridge.cs" ^
    "%~dp0src\MicRecorder.cs" ^
    "%~dp0src\HotkeyManager.cs" ^
    "%~dp0src\ConfigStore.cs" ^
    "%~dp0src\StarterSounds.cs" ^
    "%~dp0src\VirtualMicInstaller.cs" ^
    "%~dp0src\ApoInstaller.cs" ^
    "%~dp0src\AutoUpdater.cs"

if %ERRORLEVEL% neq 0 (
    echo Build failed!
    exit /b %ERRORLEVEL%
)

if not exist "%~dp0User" mkdir "%~dp0User"
echo Compiling User Edition: User\Soundpad.exe...
%CSC% /nologo /target:winexe /optimize+ /out:"%~dp0User\Soundpad.exe" ^
    /reference:System.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Windows.Forms.dll ^
    /reference:System.Xml.dll ^
    /reference:System.IO.Compression.FileSystem.dll ^
    "%~dp0src\Program.cs" ^
    "%~dp0src\MainForm.cs" ^
    "%~dp0src\ModernControls.cs" ^
    "%~dp0src\AudioDecoder.cs" ^
    "%~dp0src\AudioEngine.cs" ^
    "%~dp0src\SharedMemoryRingBuffer.cs" ^
    "%~dp0src\LiveAudioBridge.cs" ^
    "%~dp0src\MicRecorder.cs" ^
    "%~dp0src\HotkeyManager.cs" ^
    "%~dp0src\ConfigStore.cs" ^
    "%~dp0src\StarterSounds.cs" ^
    "%~dp0src\VirtualMicInstaller.cs" ^
    "%~dp0src\ApoInstaller.cs" ^
    "%~dp0src\AutoUpdater.cs"

if %ERRORLEVEL% neq 0 (
    echo User Edition build failed!
    exit /b %ERRORLEVEL%
)

echo Build succeeded: Soundpad.exe and User\Soundpad.exe
endlocal
