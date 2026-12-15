using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SoundpadApp
{
    public static class ApoInstaller
    {
        public const string ApoClsid = "{8E4A9D12-5B7C-4F31-9A2E-7C6B3D1F4091}";
        private const string FxSfxKey = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7";
        private const string FxSfxModeKey = "{d3993a3f-99c2-4402-b5ec-a92a0367664b},7";
        private const string ModeDefaultGuid = "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}";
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
                                    string val = (fx != null) ? (fx.GetValue(FxSfxKey) as string) : null;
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
                    if (onStatus != null) onStatus("Soundpad Microphone APO installed! (Reboot if Test Signing was just enabled)");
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
                            onStatus("Soundpad Microphone APO installed! (Restart PC once if Test Signing was enabled)");
                        else if (onStatus != null)
                            onStatus("APO setup returned code " + proc.ExitCode);
                    }
                }
            }
            catch
            {
                if (onStatus != null) onStatus("APO auto-setup skipped (Administrator permission declined).");
            }
        }

        public static int InstallElevated(string dllPath)
        {
            if (!File.Exists(dllPath))
                throw new FileNotFoundException("SoundpadApo.dll not found.", dllPath);

            // 1. Register COM DLL via regsvr32
            RunQuiet(Path.Combine(Environment.SystemDirectory, "regsvr32.exe"), "/s \"" + dllPath + "\"", true);

            // 2. Enable Test Signing (succeeds when Secure Boot is OFF)
            try
            {
                RunQuiet(Path.Combine(Environment.SystemDirectory, "bcdedit.exe"), "/set testsigning on", false);
            }
            catch { }

            // 3. Enable SeTakeOwnershipPrivilege so we can write TrustedInstaller-owned FxProperties
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeSecurityPrivilege");

            SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            using (RegistryKey capRoot = Registry.LocalMachine.OpenSubKey(CaptureDevicesRegPath, false))
            {
                if (capRoot != null)
                {
                    foreach (string subName in capRoot.GetSubKeyNames())
                    {
                        using (RegistryKey epRead = capRoot.OpenSubKey(subName, false))
                        {
                            if (epRead == null) continue;
                            object stateObj = epRead.GetValue("DeviceState");
                            if (!(stateObj is int) || (int)stateObj != 1) continue;
                        }

                        string epPath = CaptureDevicesRegPath + "\\" + subName;
                        GrantAdminsFullControl(epPath, admins);

                        string fxPath = epPath + "\\FxProperties";
                        using (RegistryKey epWrite = Registry.LocalMachine.OpenSubKey(epPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl))
                        {
                            if (epWrite != null)
                            {
                                using (RegistryKey fxCheck = epWrite.OpenSubKey("FxProperties", false))
                                {
                                    if (fxCheck == null)
                                    {
                                        using (RegistryKey created = epWrite.CreateSubKey("FxProperties"))
                                        {
                                            if (created != null)
                                            {
                                                created.SetValue(FxSfxKey, ApoClsid, RegistryValueKind.String);
                                                created.SetValue(FxSfxModeKey, new string[] { ModeDefaultGuid }, RegistryValueKind.MultiString);
                                            }
                                        }
                                        continue;
                                    }
                                }
                            }
                        }

                        GrantAdminsFullControl(fxPath, admins);
                        using (RegistryKey fxWrite = Registry.LocalMachine.OpenSubKey(fxPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.SetValue))
                        {
                            if (fxWrite != null)
                            {
                                fxWrite.SetValue(FxSfxKey, ApoClsid, RegistryValueKind.String);
                                fxWrite.SetValue(FxSfxModeKey, new string[] { ModeDefaultGuid }, RegistryValueKind.MultiString);
                            }
                        }
                    }
                }
            }

            // 4. Restart Windows Audio service so audiodg.exe reloads endpoints
            RunQuiet(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c net stop audiosrv /y & net start audiosrv", false);
            return 0;
        }

        public static int UninstallElevated(string dllPath)
        {
            try
            {
                EnablePrivilege("SeTakeOwnershipPrivilege");
                SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                using (RegistryKey capRoot = Registry.LocalMachine.OpenSubKey(CaptureDevicesRegPath, false))
                {
                    if (capRoot != null)
                    {
                        foreach (string subName in capRoot.GetSubKeyNames())
                        {
                            string fxPath = CaptureDevicesRegPath + "\\" + subName + "\\FxProperties";
                            try
                            {
                                GrantAdminsFullControl(fxPath, admins);
                                using (RegistryKey fx = Registry.LocalMachine.OpenSubKey(fxPath, true))
                                {
                                    if (fx != null)
                                    {
                                        string val = fx.GetValue(FxSfxKey) as string;
                                        if (string.Equals(val, ApoClsid, StringComparison.OrdinalIgnoreCase))
                                        {
                                            fx.DeleteValue(FxSfxKey, false);
                                            fx.DeleteValue(FxSfxModeKey, false);
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            if (File.Exists(dllPath))
            {
                try { RunQuiet(Path.Combine(Environment.SystemDirectory, "regsvr32.exe"), "/s /u \"" + dllPath + "\"", false); } catch { }
            }
            try { RunQuiet(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c net stop audiosrv /y & net start audiosrv", false); } catch { }
            return 0;
        }

        private static void GrantAdminsFullControl(string subKeyPath, SecurityIdentifier admins)
        {
            using (RegistryKey keyOwner = Registry.LocalMachine.OpenSubKey(
                subKeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
            {
                if (keyOwner != null)
                {
                    RegistrySecurity secOwner = keyOwner.GetAccessControl(AccessControlSections.Owner);
                    secOwner.SetOwner(admins);
                    keyOwner.SetAccessControl(secOwner);
                }
            }

            using (RegistryKey keyAcl = Registry.LocalMachine.OpenSubKey(
                subKeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadKey))
            {
                if (keyAcl != null)
                {
                    RegistrySecurity sec = keyAcl.GetAccessControl(AccessControlSections.Access);
                    sec.AddAccessRule(new RegistryAccessRule(
                        admins, RegistryRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None, AccessControlType.Allow));
                    keyAcl.SetAccessControl(sec);
                }
            }
        }

        private static void RunQuiet(string fileName, string args, bool throwOnNonZero)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process p = Process.Start(psi))
            {
                if (p != null)
                {
                    p.WaitForExit(15000);
                    if (throwOnNonZero && p.ExitCode != 0)
                        throw new Exception(Path.GetFileName(fileName) + " failed with code " + p.ExitCode);
                }
            }
        }

        private static void EnablePrivilege(string privilege)
        {
            IntPtr hToken;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out hToken))
                return;
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, privilege, out luid))
                    return;
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Luid = luid,
                    Attributes = SE_PRIVILEGE_ENABLED
                };
                AdjustTokenPrivileges(hToken, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(hToken);
            }
        }

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID Luid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr TokenHandle, [MarshalAs(UnmanagedType.Bool)] bool DisableAllPrivileges,
            ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
