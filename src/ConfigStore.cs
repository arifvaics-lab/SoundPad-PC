using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;

namespace SoundpadApp
{
    public class SoundItem
    {
        public string Name;
        public string FilePath;
        public string Hotkey;
        public int VolumePercent = 100;
        public double DurationSeconds;
        public string Format;
        public string FolderName = "General";

        [XmlIgnore]
        public DecodedAudio CachedAudio;
    }

    public class SoundpadConfig
    {
        public int MonitorDeviceId = -1;
        public int SecondaryDeviceId = -99;
        public int MicDeviceId = -1;
        public int MasterVolumePercent = 100;
        public int LiveVolumePercent = 100;
        public bool MicPassthrough = true;
        public bool BlockVoice = false;
        public string PlaybackMode = "Both"; // "Headphones", "Microphone", "Both"
        public bool AllowOverlap = false;
        public bool PromptedVirtualMicSetup = false;
        public string UpdateManifestUrl = "";
        public string StopAllHotkey = "Escape";
        public List<string> Folders = new List<string>();
        public List<SoundItem> Sounds = new List<SoundItem>();
    }

    public static class ConfigStore
    {
        public static SoundpadConfig Load(string configPath)
        {
            try
            {
                if (File.Exists(configPath))
                {
                    XmlSerializer xs = new XmlSerializer(typeof(SoundpadConfig));
                    using (FileStream fs = new FileStream(configPath, FileMode.Open, FileAccess.Read))
                    {
                        SoundpadConfig cfg = (SoundpadConfig)xs.Deserialize(fs);
                        if (cfg != null)
                        {
                            if (cfg.Sounds == null) cfg.Sounds = new List<SoundItem>();
                            if (cfg.Folders == null) cfg.Folders = new List<string>();
                            return cfg;
                        }
                    }
                }
            }
            catch
            {
                // Return fresh config if corrupted
            }
            return new SoundpadConfig();
        }

        public static void Save(string configPath, SoundpadConfig config)
        {
            try
            {
                string dir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                XmlSerializer xs = new XmlSerializer(typeof(SoundpadConfig));
                using (FileStream fs = new FileStream(configPath, FileMode.Create, FileAccess.Write))
                {
                    xs.Serialize(fs, config);
                }
            }
            catch
            {
                // Ignore save error
            }
        }
    }
}
