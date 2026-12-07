using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Ust
{
    public enum OutputKind { Speakers, Headphones, Headset, Display, Virtual, Other }

    public sealed class AudioDevice
    {
        public string Id;
        public string Name;
        public string Description;
        public OutputKind Kind;
        public int FormFactor;
        public string JackType;
        public bool Active;
        public bool Disabled;
        public int Score;
        public bool IsDefault;
        public bool IsPinnedSpeakers;
        public bool IsPinnedHeadphones;

        public bool IsVirtual { get { return Kind == OutputKind.Virtual; } }

        public int GroupOrder
        {
            get
            {
                switch (Kind)
                {
                    case OutputKind.Speakers: return 0;
                    case OutputKind.Headphones: return 1;
                    case OutputKind.Headset: return 2;
                    case OutputKind.Display: return 3;
                    case OutputKind.Other: return 4;
                    default: return 5;
                }
            }
        }

        public string KindLabel
        {
            get
            {
                switch (Kind)
                {
                    case OutputKind.Speakers: return "динамики";
                    case OutputKind.Headphones: return "наушники";
                    case OutputKind.Headset: return "гарнитура";
                    case OutputKind.Display: return "HDMI / экран";
                    case OutputKind.Virtual: return "виртуальное";
                    default: return "другое";
                }
            }
        }

        public string StateLabel
        {
            get
            {
                if (Active) return "подключено";
                if (Disabled) return "отключено в Windows";
                return "не подключено";
            }
        }
    }

    public static class AudioClassifier
    {
        private static readonly string[] VirtualMarkers = new string[]
        {
            "fxsound", "voicemeeter", "vb-audio", "vb audio", "vbcable", "virtual", "nahimic",
            "sonic studio", "sonic radar", "sonar", "voicemod", "nvidia broadcast",
            "ai noise-cancelling", "asus utility", "steam streaming", "obs virtual",
            "cable input", "cable output", "monitor of", "soundvolumeview", "equalizer apo"
        };

        private static readonly string[] HandsfreeMarkers = new string[]
        {
            "hands-free", "handsfree", "hfp", "headset hands-free"
        };

        private static readonly string[] HeadphoneMarkers = new string[]
        {
            "headphone", "headset", "earphone", "earbud", "buds", "pods", "airpods",
            "наушник", "наушники", "гарнитур", "гарнитура"
        };

        private static readonly string[] DisplayMarkers = new string[]
        {
            "hdmi", "displayport", "display port", "digital output", "digital audio",
            "nvidia", "amd high definition", "amd hd audio", "television",
            "телевизор", "монитор"
        };

        private static readonly string[] SpeakerMarkers = new string[]
        {
            "speaker", "speakers", "built-in", "internal", "динамик", "динамики",
            "realtek", "c-media", "conexant", "idt", "alc"
        };

        public static OutputKind Detect(string name, string description, int formFactor)
        {
            string text = ((name ?? string.Empty) + " " + (description ?? string.Empty)).ToLowerInvariant();

            // Virtual routing endpoints must never win an automatic switch.
            for (int i = 0; i < VirtualMarkers.Length; i++)
                if (text.Contains(VirtualMarkers[i])) return OutputKind.Virtual;

            // A display cannot describe headphones; HDMI/DP wins over the form factor.
            for (int i = 0; i < DisplayMarkers.Length; i++)
                if (text.Contains(DisplayMarkers[i])) return OutputKind.Display;

            for (int i = 0; i < HandsfreeMarkers.Length; i++)
                if (text.Contains(HandsfreeMarkers[i])) return OutputKind.Headset;

            for (int i = 0; i < HeadphoneMarkers.Length; i++)
                if (text.Contains(HeadphoneMarkers[i])) return OutputKind.Headphones;

            switch (formFactor)
            {
                case 3: return OutputKind.Headphones;
                case 5: return OutputKind.Headset;
                case 9: return OutputKind.Display;
                case 8: return OutputKind.Display;
            }

            for (int i = 0; i < SpeakerMarkers.Length; i++)
                if (text.Contains(SpeakerMarkers[i])) return OutputKind.Speakers;

            if (formFactor == 1 || formFactor == 2 || formFactor == 6) return OutputKind.Speakers;
            return OutputKind.Other;
        }

        public static int Score(AudioDevice device)
        {
            int score = 0;
            if (device.Active) score += 100;
            if (device.Kind == OutputKind.Headphones) score += 40;
            if (device.Kind == OutputKind.Speakers) score += 20;
            if (device.FormFactor == 3) score += 30;
            if (device.FormFactor == 5) score += 15;
            if (device.Kind == OutputKind.Headset) score -= 40;

            string combined = ((device.Name ?? string.Empty) + " " + (device.Description ?? string.Empty)).ToLowerInvariant();
            if (combined.Contains("hands-free")) score -= 60;
            if (combined.Contains("realtek") || combined.Contains("c-media") ||
                combined.Contains("built-in") || combined.Contains("динамики")) score += 10;
            return score;
        }
    }

    /// <summary>Everything the app knows about the current audio configuration of this PC.</summary>
    public sealed class AudioCatalog
    {
        public List<AudioDevice> Devices = new List<AudioDevice>();
        public string DefaultId;
        public string DefaultName;

        public static AudioCatalog Load(AudioManager manager, AppSettings settings)
        {
            var catalog = new AudioCatalog();
            catalog.DefaultId = manager.GetDefaultId(ERole.Console);

            IList<RawEndpoint> raw = manager.Enumerate(DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged | DeviceState.NotPresent);

            foreach (RawEndpoint endpoint in raw)
            {
                var device = new AudioDevice();
                device.Id = endpoint.Id;
                device.Name = endpoint.Name;
                device.Description = endpoint.Description;
                device.FormFactor = endpoint.FormFactor;
                device.JackType = endpoint.JackSubType;
                device.Active = endpoint.IsActive;
                device.Disabled = endpoint.IsDisabled;
                device.Kind = AudioClassifier.Detect(endpoint.Name, endpoint.Description, endpoint.FormFactor);
                device.Score = AudioClassifier.Score(device);
                device.IsDefault = string.Equals(endpoint.Id, catalog.DefaultId, StringComparison.OrdinalIgnoreCase);
                device.IsPinnedSpeakers = !string.IsNullOrEmpty(settings.SpeakersId) &&
                    string.Equals(endpoint.Id, settings.SpeakersId, StringComparison.OrdinalIgnoreCase);
                device.IsPinnedHeadphones = !string.IsNullOrEmpty(settings.HeadphonesId) &&
                    string.Equals(endpoint.Id, settings.HeadphonesId, StringComparison.OrdinalIgnoreCase);

                if (device.IsDefault) catalog.DefaultName = device.Name;
                catalog.Devices.Add(device);
            }

            if (catalog.DefaultId != null && catalog.DefaultName == null)
            {
                AudioDevice match = catalog.Find(catalog.DefaultId);
                if (match != null) catalog.DefaultName = match.Name;
            }

            return catalog;
        }

        public AudioDevice Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return Devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public List<AudioDevice> ActiveUsable
        {
            get { return Devices.Where(d => d.Active && !d.IsVirtual).OrderBy(d => d.GroupOrder).ThenByDescending(d => d.Score).ToList(); }
        }

        public List<AudioDevice> CycleOrder
        {
            get
            {
                var list = ActiveUsable;
                var distinct = new List<AudioDevice>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (AudioDevice device in list)
                {
                    if (seen.Add(device.Id)) distinct.Add(device);
                }
                // Prefer the single best speaker and the single best headphone output; keep extra outputs
                // (second headset, HDMI screen) available further down the cycle.
                var best = new List<AudioDevice>();
                var bestSpeakers = distinct.Where(d => d.Kind == OutputKind.Speakers).FirstOrDefault();
                var bestHeadphones = distinct.Where(d => d.Kind == OutputKind.Headphones || d.Kind == OutputKind.Headset).FirstOrDefault();
                if (bestSpeakers != null) best.Add(bestSpeakers);
                if (bestHeadphones != null && bestHeadphones != bestSpeakers) best.Add(bestHeadphones);
                foreach (AudioDevice device in distinct)
                {
                    if (!best.Contains(device)) best.Add(device);
                }
                return best;
            }
        }

        public AudioDevice BestSpeakers()
        {
            var candidates = ActiveUsable.Where(d => d.Kind == OutputKind.Speakers).ToList();
            if (candidates.Count == 0) candidates = ActiveUsable.Where(d => d.Kind == OutputKind.Other).ToList();
            return candidates.OrderByDescending(d => d.Score).FirstOrDefault();
        }

        public AudioDevice BestHeadphones()
        {
            var candidates = ActiveUsable.Where(d => d.Kind == OutputKind.Headphones || d.Kind == OutputKind.Headset).ToList();
            return candidates.OrderByDescending(d => d.Score).FirstOrDefault();
        }

        public AudioDevice BestDisplay()
        {
            return ActiveUsable.Where(d => d.Kind == OutputKind.Display).OrderByDescending(d => d.Score).FirstOrDefault();
        }

        /// <summary>A disabled endpoint that looks like headphones, so it can be re-enabled.</summary>
        public AudioDevice HiddenHeadphones()
        {
            return Devices.Where(d => !d.Active && d.Disabled &&
                (d.Kind == OutputKind.Headphones || d.Kind == OutputKind.Headset))
                .OrderByDescending(d => d.Score).FirstOrDefault();
        }

        public int PhysicalOutputCount
        {
            get
            {
                return ActiveUsable.Count(d => d.Kind != OutputKind.Display);
            }
        }

        public bool LikelySharedJack
        {
            get
            {
                // One physical output only, and nothing headphone shaped: speakers and a 3.5 mm jack
                // share a single hardware pin on this chipset. Windows cannot retask that pin.
                return PhysicalOutputCount == 1 && BestHeadphones() == null && BestDisplay() == null;
            }
        }

        public string Describe(bool includeAll)
        {
            var visible = Devices.Where(d => includeAll || d.Active || d.Disabled).ToList();
            var builder = new StringBuilder();
            builder.AppendLine("Устройства вывода звука (" + visible.Count + " из " + Devices.Count + "):");
            int index = 0;
            foreach (AudioDevice device in visible.OrderBy(d => d.GroupOrder).ThenByDescending(d => d.Score))
            {
                index++;
                var flags = new StringBuilder();
                if (device.IsDefault) flags.Append(" [по умолчанию]");
                if (device.IsPinnedSpeakers) flags.Append(" [закреплено: динамики]");
                if (device.IsPinnedHeadphones) flags.Append(" [закреплено: наушники]");
                if (!device.Active) flags.Append(" (" + device.StateLabel + ")");
                builder.AppendLine(string.Format("  {0,2}. {1}{2}", index, device.Name, flags));
                builder.AppendLine(string.Format("      тип: {0}, состояние: {1}", device.KindLabel, device.StateLabel));
                builder.AppendLine("      id: " + device.Id);
            }
            if (LikelySharedJack)
            {
                builder.AppendLine();
                builder.AppendLine("ВНИМАНИЕ: на этом ПК найден только один физический выход.");
                builder.AppendLine("Похоже, динамики и разъём 3.5 мм используют общий тракт (типично для C-Media / ASUS");
                builder.AppendLine("и части ноутбуков). Windows не умеет программно разделять такой разъём: переключение");
                builder.AppendLine("наушников/динамиков делает только драйверный пульт производителя. Приложение всё равно");
                builder.AppendLine("переключит звук на USB / Bluetooth / HDMI, как только такое устройство появится.");
            }
            return builder.ToString();
        }
    }

    public enum SwitchTarget { Speakers, Headphones, Next, Previous }

    public sealed class SwitchOutcome
    {
        public bool Success;
        public string Message;
        public AudioDevice Device;
    }

    public static class Switcher
    {
        public static SwitchOutcome Apply(AudioManager manager, AppSettings settings, SwitchTarget target)
        {
            var outcome = new SwitchOutcome();
            AudioCatalog catalog = AudioCatalog.Load(manager, settings);
            AudioDevice device = null;

            switch (target)
            {
                case SwitchTarget.Speakers:
                    device = PickPinned(catalog, settings.SpeakersId);
                    if (device == null || !device.Active) device = catalog.BestSpeakers();
                    break;

                case SwitchTarget.Headphones:
                    device = PickPinned(catalog, settings.HeadphonesId);
                    if (device == null || !device.Active) device = catalog.BestHeadphones();
                    if (device == null && settings.TryHiddenEndpoints)
                    {
                        AudioDevice hidden = catalog.HiddenHeadphones();
                        if (hidden != null && manager.SetVisibility(hidden.Id, true))
                        {
                            Thread.Sleep(250);
                            catalog = AudioCatalog.Load(manager, settings);
                            device = catalog.Find(hidden.Id);
                            if (device != null && !device.Active) device = null;
                            if (device != null) Log.Write("Enabled the hidden headphone endpoint: " + device.Name);
                        }
                    }
                    break;

                case SwitchTarget.Next:
                    if (catalog.CycleOrder.Count <= 1)
                    {
                        outcome.Success = false;
                        outcome.Message = SingleOutputMessage(catalog);
                        return outcome;
                    }
                    device = Neighbour(catalog, 1);
                    break;

                case SwitchTarget.Previous:
                    if (catalog.CycleOrder.Count <= 1)
                    {
                        outcome.Success = false;
                        outcome.Message = SingleOutputMessage(catalog);
                        return outcome;
                    }
                    device = Neighbour(catalog, -1);
                    break;
            }

            if (device == null)
            {
                outcome.Success = false;
                outcome.Message = NoTargetMessage(catalog, target);
                return outcome;
            }

            if (device.IsDefault)
            {
                outcome.Success = true;
                outcome.Device = device;
                outcome.Message = "Уже используется: " + device.Name;
                return outcome;
            }

            string error;
            if (!manager.SetDefault(device.Id, out error))
            {
                outcome.Success = false;
                outcome.Device = device;
                outcome.Message = "Не удалось переключить на «" + device.Name + "»: " + error;
                Log.Write(outcome.Message);
                return outcome;
            }

            settings.LastManualSwitchUtc = DateTime.UtcNow;
            outcome.Success = true;
            outcome.Device = device;
            outcome.Message = "Звук переключён на: " + device.Name;
            Log.Write(outcome.Message);
            return outcome;
        }

        private static AudioDevice PickPinned(AudioCatalog catalog, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            AudioDevice pinned = catalog.Find(id);
            if (pinned != null && pinned.Active) return pinned;
            return null;
        }

        private static AudioDevice Neighbour(AudioCatalog catalog, int direction)
        {
            List<AudioDevice> order = catalog.CycleOrder;
            if (order.Count == 0) return null;
            if (order.Count == 1) return order[0];

            int index = order.FindIndex(d => string.Equals(d.Id, catalog.DefaultId, StringComparison.OrdinalIgnoreCase));
            if (index < 0) index = direction > 0 ? -1 : 0;
            int next = (index + direction) % order.Count;
            if (next < 0) next += order.Count;
            return order[next];
        }

        public static string SingleOutputMessage(AudioCatalog catalog)
        {
            if (catalog.LikelySharedJack)
                return "Сейчас подключён только один выход — «" + (catalog.DefaultName ?? "динамики") + "». " +
                       "Динамики и разъём 3.5 мм на этом ПК используют общий тракт, Windows не разделяет их программно. " +
                       "Подключите USB/Bluetooth-наушники — звук переключится на них автоматически.";
            return "Сейчас подключён только один выход: " + (catalog.DefaultName ?? "не определён") + ".";
        }

        public static string NoTargetMessage(AudioCatalog catalog, SwitchTarget target)
        {
            if (target == SwitchTarget.Headphones && catalog.HiddenHeadphones() != null)
                return "Наушники есть в системе, но отключены. Включите их в «Звук» Windows или запустите с --list и выберите вручную.";

            if (catalog.LikelySharedJack)
                return "На этом ПК один физический выход: динамики и разъём 3.5 мм общие. " +
                       "Windows не переключает такой разъём программно — подключите USB/Bluetooth-наушники, " +
                       "и приложение переключит звук на них автоматически.";

            return "Подходящее устройство вывода не найдено. Подключите наушники или проверьте список командой --list.";
        }
    }
}