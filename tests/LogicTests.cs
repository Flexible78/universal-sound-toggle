using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Ust.Tests
{
    /// <summary>
    /// Hardware independent checks. These prove the app behaves correctly on the audio layouts of
    /// other PCs: Realtek laptops, HDMI desktops, Bluetooth headsets and single-output machines.
    /// </summary>
    internal static class Runner
    {
        private static int _failures;

        private static void Check(bool condition, string message)
        {
            if (condition) Console.WriteLine("  PASS  " + message);
            else { Console.WriteLine("  FAIL  " + message); _failures++; }
        }

        private static AudioDevice Device(string name, int formFactor, bool active)
        {
            var device = new AudioDevice();
            device.Id = "id:" + name;
            device.Name = name;
            device.FormFactor = formFactor;
            device.Active = active;
            device.Kind = AudioClassifier.Detect(name, null, formFactor);
            device.Score = AudioClassifier.Score(device);
            return device;
        }

        private static AudioCatalog Catalog(params AudioDevice[] devices)
        {
            var catalog = new AudioCatalog();
            catalog.Devices.AddRange(devices);
            return catalog;
        }

        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            Console.WriteLine("[classification]");
            Check(AudioClassifier.Detect("Динамики (Realtek(R) Audio)", null, 1) == OutputKind.Speakers, "Realtek speakers are speakers");
            Check(AudioClassifier.Detect("Наушники (Realtek(R) Audio)", null, 3) == OutputKind.Headphones, "Realtek jack headphones are headphones");
            Check(AudioClassifier.Detect("Headphones (2- USB Audio)", null, 3) == OutputKind.Headphones, "USB headphones are headphones");
            Check(AudioClassifier.Detect("Головной телефон (Galaxy Buds Hands-Free)", null, 5) == OutputKind.Headset, "Bluetooth hands-free is a headset");
            Check(AudioClassifier.Detect("Digital Audio (HDMI) (High Definition Audio Device)", null, 9) == OutputKind.Display, "HDMI output is a display output");
            Check(AudioClassifier.Detect("NVIDIA Output (NVIDIA High Definition Audio)", null, 0) == OutputKind.Display, "NVIDIA output is a display output");
            Check(AudioClassifier.Detect("FxSound Speakers (FxSound Audio Enhancer)", null, 1) == OutputKind.Virtual, "FxSound is virtual");
            Check(AudioClassifier.Detect("VoiceMeeter Input (VB-Audio VoiceMeeter VAIO)", null, 1) == OutputKind.Virtual, "VoiceMeeter is virtual");
            Check(AudioClassifier.Detect("Speakers (Realtek(R) Audio)", null, 1) == OutputKind.Speakers, "English speakers name is speakers");

            Console.WriteLine("[scoring]");
            AudioDevice a2dp = Device("Наушники (soundcore Liberty 4 NC)", 3, true);
            AudioDevice hfp = Device("Головной телефон (soundcore Liberty 4 NC Hands-Free)", 5, true);
            Check(a2dp.Score > hfp.Score, "stereo Bluetooth beats the mono hands-free profile");

            Console.WriteLine("[selection on a laptop with a shared Realtek jack]");
            AudioCatalog laptop = Catalog(Device("Динамики (Realtek(R) Audio)", 1, true));
            Check(laptop.BestSpeakers() != null, "built-in speakers are found");
            Check(laptop.BestHeadphones() == null, "no separate headphone endpoint exists");
            Check(laptop.LikelySharedJack, "detected as a shared 3.5 mm jack");
            Check(Switcher.SingleOutputMessage(laptop).Contains("3.5"), "explains the jack situation instead of failing silently");

            Console.WriteLine("[selection on a laptop with a separate headphone endpoint]");
            AudioCatalog separate = Catalog(
                Device("Динамики (Realtek(R) Audio)", 1, true),
                Device("Наушники (Realtek(R) Audio)", 3, true));
            Check(!separate.LikelySharedJack, "not treated as a shared jack");
            Check(separate.BestHeadphones().Name.Contains("Наушники"), "headphone endpoint wins");
            Check(separate.CycleOrder.Count == 2, "cycle contains both outputs");
            Check(separate.CycleOrder[0].Kind == OutputKind.Speakers, "cycle starts with speakers");
            Check(separate.CycleOrder[1].Kind == OutputKind.Headphones, "second step is headphones");

            Console.WriteLine("[selection with Bluetooth and HDMI connected]");
            AudioCatalog rich = Catalog(
                Device("Динамики (Realtek(R) Audio)", 1, true),
                Device("Наушники (Bluetooth A2DP)", 3, true),
                Device("Головной телефон (Speakerphone Hands-Free)", 5, true),
                Device("Digital Audio (HDMI)", 9, true),
                Device("FxSound Speakers (FxSound Audio Enhancer)", 1, true),
                Device("Наушники (old wired set)", 3, false));
            Check(rich.ActiveUsable.All(d => !d.IsVirtual), "virtual endpoints never enter the cycle");
            Check(rich.CycleOrder.All(d => d.Active), "unplugged endpoints never enter the cycle");
            Check(rich.BestHeadphones().Name.Contains("A2DP"), "stereo headset chosen over hands-free");
            Check(rich.BestSpeakers().Name.Contains("Realtek"), "real speakers chosen over FxSound");
            Check(!rich.LikelySharedJack, "a PC with HDMI does not look like a shared jack");

            Console.WriteLine("[selection with nothing connected]");
            AudioCatalog empty = Catalog();
            Check(empty.BestSpeakers() == null && empty.BestHeadphones() == null, "no crash without any output");
            Check(empty.CycleOrder.Count == 0, "empty cycle");

            Console.WriteLine("[hotkey parsing]");
            int mods, vk;
            Check(HotkeyUtil.TryParse("Ctrl+Alt+S", out mods, out vk) && vk == (int)Keys.S && (mods & HotkeyUtil.ModControl) != 0, "parses Ctrl+Alt+S");
            Check(HotkeyUtil.TryParse("F9", out mods, out vk) && vk == 0x78 && mods == 0, "parses a bare F9");
            Check(!HotkeyUtil.TryParse("Ctrl+", out mods, out vk), "rejects a malformed hotkey");
            Check(!HotkeyUtil.TryParse("nonsense", out mods, out vk), "rejects an unknown key");

            Console.WriteLine();
            if (_failures == 0) { Console.WriteLine("All logic tests passed."); return 0; }
            Console.WriteLine(_failures + " check(s) failed.");
            return 1;
        }
    }
}