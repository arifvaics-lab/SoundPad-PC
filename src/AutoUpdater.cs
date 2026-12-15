using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows.Forms;

namespace SoundpadApp
{
    public static class AutoUpdater
    {
        public const string CurrentVersion = "1.0.2";
        public const string DefaultManifestUrl = "https://raw.githubusercontent.com/arifvaics-lab/SoundPad/main/release/version.txt";

        public class UpdateInfo
        {
            public string Version;
            public string DownloadUrl;
        }

        public static UpdateInfo CheckForUpdate(string manifestUrl)
        {
            if (string.IsNullOrWhiteSpace(manifestUrl))
                return null;

            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            using (WebClient wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "Soundpad-AutoUpdater/1.0");
                string content = wc.DownloadString(manifestUrl.Trim());
                if (string.IsNullOrWhiteSpace(content)) return null;

                string[] lines = content.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length < 2) return null;

                string remoteVerStr = lines[0].Trim().TrimStart('v', 'V');
                string exeUrl = lines[1].Trim();

                Version remoteVer;
                Version localVer = new Version(CurrentVersion);
                if (Version.TryParse(remoteVerStr, out remoteVer) && remoteVer > localVer && !string.IsNullOrEmpty(exeUrl))
                {
                    return new UpdateInfo { Version = remoteVerStr, DownloadUrl = exeUrl };
                }
            }
            return null;
        }

        public static void DownloadAndRestartWithNewExe(string downloadUrl)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            string currentExe = Application.ExecutablePath;
            string tempNewExe = Path.Combine(Path.GetTempPath(), "Soundpad_new_" + Guid.NewGuid().ToString("N") + ".exe");
            string batPath = Path.Combine(Path.GetTempPath(), "Soundpad_updater_" + Guid.NewGuid().ToString("N") + ".bat");

            using (WebClient wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "Soundpad-AutoUpdater/1.0");
                wc.DownloadFile(downloadUrl, tempNewExe);
            }

            // Basic PE/EXE validation (MZ header and reasonable size)
            FileInfo fi = new FileInfo(tempNewExe);
            if (!fi.Exists || fi.Length < 50000)
                throw new Exception("Downloaded update file is invalid or incomplete.");

            using (FileStream fs = new FileStream(tempNewExe, FileMode.Open, FileAccess.Read))
            {
                int b1 = fs.ReadByte();
                int b2 = fs.ReadByte();
                if (b1 != 'M' || b2 != 'Z')
                    throw new Exception("Downloaded file is not a valid Windows executable.");
            }

            string script =
                "@echo off\r\n" +
                "timeout /t 2 /nobreak >nul\r\n" +
                ":retry\r\n" +
                "copy /y \"" + tempNewExe + "\" \"" + currentExe + "\" >nul 2>&1\r\n" +
                "if errorlevel 1 (\r\n" +
                "    timeout /t 1 /nobreak >nul\r\n" +
                "    goto retry\r\n" +
                ")\r\n" +
                "del /f /q \"" + tempNewExe + "\" >nul 2>&1\r\n" +
                "start \"\" \"" + currentExe + "\"\r\n" +
                "del /f /q \"%~f0\" >nul 2>&1\r\n";

            File.WriteAllText(batPath, script);

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = batPath,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = true
            };
            Process.Start(psi);
            Application.Exit();
        }
    }
}

