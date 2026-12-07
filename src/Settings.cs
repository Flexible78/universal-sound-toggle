using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Forms;

namespace Ust
{
    /// <summary>Very small append-only log with a size cap. Kept next to the settings so support is possible on any PC.</summary>
    public static class Log
    {
        private static readonly object Sync = new object();
        private const long MaxBytes = 256 * 1024;

        public static string FilePath
        {
            get { return Path.Combine(AppSettings.HomeDirectory, "log.txt"); }
        }

        public static void Write(string message)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(AppSettings.HomeDirectory);
                    var file = new FileInfo(FilePath);
                    if (file.Exists && file.Length > MaxBytes) file.Delete();
                    File.AppendAllText(FilePath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message + Environment.NewLine,
                        Encoding.UTF8);
                }
            }
            catch (Exception) { }
        }
    }

    [DataContract]
    public sealed class AppSettings
    {
        [DataMember(Order = 1)] public string Hotkey = "Ctrl+Alt+S";
        [DataMember(Order = 2)] public bool AutoSwitch = true;
        [DataMember(Order = 3)] public bool Notify = true;
        [DataMember(Order = 4)] public bool TryHiddenEndpoints = true;
        [DataMember(Order = 5)] public string SpeakersId;
        [DataMember(Order = 6)] public string SpeakersName;
        [DataMember(Order = 7)] public string HeadphonesId;
        [DataMember(Order = 8)] public string HeadphonesName;

        [IgnoreDataMember] public DateTime LastManualSwitchUtc = DateTime.MinValue;

        public static string HomeDirectory
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("UST_HOME");
                if (!string.IsNullOrWhiteSpace(custom)) return custom;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UniversalSoundToggle");
            }
        }

        public static string SettingsPath { get { return Path.Combine(HomeDirectory, "settings.json"); } }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    using (var stream = File.OpenRead(SettingsPath))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(AppSettings));
                        var loaded = (AppSettings)serializer.ReadObject(stream);
                        if (loaded != null) { loaded.Normalize(); return loaded; }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("Settings were unreadable, starting from defaults: " + ex.Message);
            }
            var fresh = new AppSettings();
            fresh.Normalize();
            return fresh;
        }

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Hotkey)) Hotkey = "Ctrl+Alt+S";
            int modifiers, virtualKey;
            if (!HotkeyUtil.TryParse(Hotkey, out modifiers, out virtualKey)) Hotkey = "Ctrl+Alt+S";
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(HomeDirectory);
                using (var stream = File.Create(SettingsPath))
                {
                    var serializer = new DataContractJsonSerializer(typeof(AppSettings));
                    serializer.WriteObject(stream, this);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Could not save settings: " + ex.Message);
            }
        }
    }

    public static class HotkeyUtil
    {
        public const int ModAlt = 0x0001;
        public const int ModControl = 0x0002;
        public const int ModShift = 0x0004;
        public const int ModWin = 0x0008;

        public static readonly string[] Presets = new string[]
        {
            "Ctrl+Alt+S", "Ctrl+Alt+A", "Ctrl+Alt+D", "Ctrl+Shift+S", "Ctrl+Shift+F9", "Ctrl+F9", "F9", "Alt+S"
        };

        public static bool TryParse(string text, out int modifiers, out int virtualKey)
        {
            modifiers = 0;
            virtualKey = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string[] parts = text.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;

            for (int i = 0; i < parts.Length; i++)
            {
                string token = parts[i].Trim();
                if (token.Length == 0) return false;

                if (i < parts.Length - 1)
                {
                    switch (token.ToLowerInvariant())
                    {
                        case "ctrl": case "control": modifiers |= ModControl; break;
                        case "alt": modifiers |= ModAlt; break;
                        case "shift": modifiers |= ModShift; break;
                        case "win": case "windows": modifiers |= ModWin; break;
                        default: return false;
                    }
                    continue;
                }

                string key = token.ToUpperInvariant();
                if (key.Length == 1)
                {
                    char c = key[0];
                    if (c >= 'A' && c <= 'Z') { virtualKey = c; return true; }
                    if (c >= '0' && c <= '9') { virtualKey = c; return true; }
                    return false;
                }
                if (key.Length >= 2 && key[0] == 'F')
                {
                    int number;
                    if (int.TryParse(key.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) && number >= 1 && number <= 24)
                    {
                        virtualKey = 0x70 + number - 1;
                        return true;
                    }
                }
                if (key.Length >= 2 && key[0] == '0')
                {
                    return false;
                }
                return false;
            }
            return false;
        }

        public static string Describe(int modifiers, int virtualKey)
        {
            var builder = new StringBuilder();
            if ((modifiers & ModControl) != 0) builder.Append("Ctrl+");
            if ((modifiers & ModAlt) != 0) builder.Append("Alt+");
            if ((modifiers & ModShift) != 0) builder.Append("Shift+");
            if ((modifiers & ModWin) != 0) builder.Append("Win+");
            if (virtualKey >= 0x70 && virtualKey <= 0x87) builder.Append("F").Append(virtualKey - 0x70 + 1);
            else builder.Append((char)virtualKey);
            return builder.ToString();
        }

        /// <summary>Captures the modifiers of a live key event, for the hotkey editor.</summary>
        public static int ModifiersFromKeys(Keys keyData)
        {
            int modifiers = 0;
            if ((keyData & Keys.Control) != 0) modifiers |= ModControl;
            if ((keyData & Keys.Alt) != 0) modifiers |= ModAlt;
            if ((keyData & Keys.Shift) != 0) modifiers |= ModShift;
            return modifiers;
        }
    }
}