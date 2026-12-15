using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SoundpadApp
{
    public static class ApoInstaller
    {
        public const string ApoClsid = "{8E4A9D12-5B7C-4F31-9A2E-7C6B3D1F4091}";
        private const string FxPropKey = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6";
        private const string CaptureDevicesRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";

        public static string GetExpectedDllPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoundpadApo.dll");
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool IsApoRegisteredAndBound(string dllPath)
        {
            try
            {
                using (RegistryKey clsidKey = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + ApoClsid + @"\InprocServer32", false))
                {
                    if (clsidKey == null) return false;
                    string regPath = clsidKey.GetValue(null) as string;
                    if (!string.Equals(regPath, dllPath, StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                using (RegistryKey capRoot = Registry.LocalMachine.OpenSubKey(CaptureDevicesRegPath, false))
                {
                    if (capRoot == null) return false;
                    foreach (string subName in capRoot.GetSubKeyNames())
                    {
                        using (RegistryKey ep = capRoot.OpenSubKey(subName, false))
                        {
                            if (ep == null) continue;
                            object stateObj = ep.GetValue("DeviceState");
                            if (stateObj is int && (int)stateObj == 1)
                            {
                                using (RegistryKey fx = ep.OpenSubKey("FxProperties", false))
                                {
                                    string val = (fx != null) ? (fx.GetValue(FxPropKey) as string) : null;
                                    if (!string.Equals(val, ApoClsid, StringComparison.OrdinalIgnoreCase))
                                        return false;
                                }
                            }
                        }
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Called on startup. If SoundpadApo.dll is next to Soundpad.exe and not yet registered/bound,
        /// elevates to Administrator if needed and installs it automatically.
        /// </summary>
        public static void EnsureInstalledIfPresent(Action<string> onStatus)
        {
            string dllPath = GetExpectedDllPath();
            if (!File.Exists(dllPath))
                return;

            if (IsApoRegisteredAndBound(dllPath))
                return;

            if (IsAdministrator())
            {
                try
                {
                    if (onStatus != null) onStatus("Installing Soundpad Microphone APO driver...");
                    InstallElevated(dllPath);
                    if (onStatus != null) onStatus("Soundpad Microphone APO installed & active!");
                }
                catch (Exception ex)
                {
                    if (onStatus != null) onStatus("APO setup warning: " + ex.Message);
                }
                return;
            }

            try
            {
                if (onStatus != null) onStatus("Requesting Administrator permission to register SoundpadApo.dll...");
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = "--install-apo",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using (Process proc = Process.Start(psi))
                {
                    if (proc != null)
                    {
                        proc.WaitForExit();
                        if (proc.ExitCode == 0 && onStatus != null)
                            onStatus("Soundpad Microphone APO installed & active!");
                    }
                }
            }
            catch
            {
                // User cancelled UAC or elevation failed — continue running without crashing
                if (onStatus != null) onStatus("APO auto-setup skipped (Administrator permission declined).");
            }
        }

        public static int InstallElevated(string dllPath)
        {
            if (!File.Exists(dllPath))
                throw new FileNotFoundException("SoundpadApo.dll not found.", dllPath);

            // 1. Register COM DLL via regsvr32
            ProcessStartInfo regPsi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "regsvr32.exe"),
                Arguments = "/s \"" + dllPath + "\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process p = Process.Start(regPsi))
            {
                if (p != null)
                {
                    p.WaitForExit();
                    if (p.ExitCode != 0)
                        throw new Exception("regsvr32 failed with exit code " + p.ExitCode);
                }
            }

            // 2. Attach APO CLSID to active capture endpoints' FxProperties
            using (RegistryKey capRoot = Registry.LocalMachine.OpenSubKey(CaptureDevicesRegPath, true))
            {
                if (capRoot != null)
                {
                    foreach (string subName in capRoot.GetSubKeyNames())
                    {
                        using (RegistryKey ep = capRoot.OpenSubKey(subName, true))
                        {
                            if (ep == null) continue;
                            object stateObj = ep.GetValue("DeviceState");
                            if (stateObj is int && (int)stateObj == 1)
                            {
                                using (RegistryKey fx = ep.CreateSubKey("FxProperties"))
                                {
                                    if (fx != null)
                                        fx.SetValue(FxPropKey, ApoClsid, RegistryValueKind.String);
                                }
                            }
                        }
                    }
                }
            }

            // 3. Restart Windows Audio service so audiodg.exe loads the APO
            RestartAudioService();
            return 0;
        }

        private static void RestartAudioService()
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = "/c net stop audiosrv /y & net start audiosrv",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process p = Process.Start(psi))
            {
                if (p != null) p.WaitForExit(15000);
            }
        }
    }
}
