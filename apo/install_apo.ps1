<#
.SYNOPSIS
    Registers SoundpadApo.dll and attaches it to the default Windows Microphone FxProperties.
    Must be run as Administrator on a Windows PC with Test Signing enabled (or EV/WHQL signed DLL).
#>
param(
    [string]$DllPath = "$PSScriptRoot\x64\Release\SoundpadApo.dll",
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"
$clsid = "{8E4A9D12-5B7C-4F31-9A2E-7C6B3D1F4091}"
$fxPropKey = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6" # PKEY_FX_EndpointEffectClsid

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "Please run this script as Administrator."
    exit 1
}

# Find default Capture endpoint ID via MMDevice registry
$captureRoot = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture"
$activeEndpoints = Get-ChildItem $captureRoot | Where-Object {
    (Get-ItemProperty $_.PSPath).DeviceState -eq 1
}

if ($Uninstall) {
    foreach ($ep in $activeEndpoints) {
        $fxPath = Join-Path $ep.PSPath "FxProperties"
        if (Test-Path $fxPath) {
            Remove-ItemProperty -Path $fxPath -Name $fxPropKey -ErrorAction SilentlyContinue
        }
    }
    if (Test-Path $DllPath) {
        Start-Process regsvr32.exe -ArgumentList "/s /u `"$DllPath`"" -Wait
    }
    Restart-Service audiosrv -Force
    Write-Host "Soundpad APO uninstalled and Windows Audio restarted." -ForegroundColor Green
    exit 0
}

if (-not (Test-Path $DllPath)) {
    Write-Error "SoundpadApo.dll not found at: $DllPath. Build SoundpadApo.vcxproj (Release|x64) in Visual Studio first."
    exit 1
}

Write-Host "Registering COM APO DLL..."
Start-Process regsvr32.exe -ArgumentList "/s `"$DllPath`"" -Wait

foreach ($ep in $activeEndpoints) {
    $fxPath = Join-Path $ep.PSPath "FxProperties"
    if (-not (Test-Path $fxPath)) {
        New-Item -Path $fxPath -Force | Out-Null
    }
    Set-ItemProperty -Path $fxPath -Name $fxPropKey -Value $clsid
    Write-Host "Attached APO CLSID to capture endpoint: $($ep.PSChildName)"
}

Write-Host "Restarting Windows Audio service..."
Restart-Service audiosrv -Force
Write-Host "Done! Note: For unsigned local builds, ensure Test Signing is enabled (bcdedit /set testsigning on) and reboot." -ForegroundColor Green
