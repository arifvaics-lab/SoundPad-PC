using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;

namespace SoundpadApp
{
    public static class VirtualMicInstaller
    {
        public static void DownloadAndInstall(Action<string> onProgress, out bool needsReboot)
        {
            needsReboot = false;
            // Enable TLS 1.2 (3072) for .NET 4.x
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;

            string tempRoot = Path.Combine(Path.GetTempPath(), "Soundpad_VBCable");
            string zipPath = Path.Combine(tempRoot, "vbcable.zip");
            string extractDir = Path.Combine(tempRoot, "extracted");

            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
            Directory.CreateDirectory(tempRoot);

            if (onProgress != null) onProgress("Checking official VB-CABLE download...");

            string pageUrl = "https://vb-audio.com/Cable/";
            string downloadUrl = null;

            using (WebClient wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                string html = wc.DownloadString(pageUrl);
                Match m = Regex.Match(html, @"href\s*=\s*[""']([^""']*VBCABLE_Driver_Pack[^""']*\.zip)[""']", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string rel = m.Groups[1].Value;
                    Uri resolved;
                    if (Uri.TryCreate(new Uri(pageUrl), rel, out resolved))
                        downloadUrl = resolved.AbsoluteUri;
                }
            }

            if (string.IsNullOrEmpty(downloadUrl))
                throw new Exception("Could not locate VB-CABLE download link from vb-audio.com/Cable.");

            if (onProgress != null) onProgress("Downloading VB-CABLE driver package...");
            using (WebClient wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                wc.DownloadFile(downloadUrl, zipPath);
            }

            if (onProgress != null) onProgress("Extracting driver files...");
            ZipFile.ExtractToDirectory(zipPath, extractDir);

            string setupName = Environment.Is64BitOperatingSystem ? "VBCABLE_Setup_x64.exe" : "VBCABLE_Setup.exe";
            string[] matches = Directory.GetFiles(extractDir, setupName, SearchOption.AllDirectories);
            if (matches.Length == 0)
                matches = Directory.GetFiles(extractDir, "VBCABLE_Setup*.exe", SearchOption.AllDirectories);

            if (matches.Length == 0)
                throw new Exception("Installer executable not found inside VB-CABLE package.");

            if (onProgress != null) onProgress("Launching driver installer (please allow Admin prompt)...");
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = matches[0],
                WorkingDirectory = Path.GetDirectoryName(matches[0]),
                UseShellExecute = true,
                Verb = "runas"
            };

            using (Process proc = Process.Start(psi))
            {
                if (proc != null)
                {
                    proc.WaitForExit();
                    needsReboot = true;
                }
            }
        }
    }
}
