using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Ust
{
    internal static class Program
    {
        internal const string Version = "1.0.0";
        internal const string MutexName = "Local\\UniversalSoundToggle.Instance";
        internal const string PipeName = "UniversalSoundToggle.Cmd";

        private static bool _consoleReady;

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0) return RunTray();
                if (Has(args, "--help", "-h", "/?", "-?", "--?")) { EnsureConsole(); PrintHelp(); return 0; }
                if (Has(args, "--version", "-v", "--ver")) { EnsureConsole(); WriteLine("Universal Sound Toggle " + Version); return 0; }
                if (Has(args, "--tray", "--start")) return RunTray();
                if (Has(args, "--window", "--settings", "--ui")) return RunWindow();

                return RunCommand(args);
            }
            catch (Exception ex)
            {
                Log.Write("Fatal: " + ex);
                EnsureConsole();
                WriteLine("Ошибка: " + ex.Message);
                return 1;
            }
        }

        #region Tray

        private static int RunTray()
        {
            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    // Already running: just ask the running copy to show its window.
                    string reply;
                    TrayIpc.TrySend("show", out reply);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (var controller = new TrayController())
                {
                    controller.Start();
                    Application.Run(new ApplicationContext());
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        private static int RunWindow()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var settings = AppSettings.Load();
            using (var manager = new AudioManager())
            {
                using (var window = new DeviceWindow(manager, settings, delegate { settings.Save(); }))
                {
                    Application.Run(window);
                }
            }
            return 0;
        }

        #endregion

        #region Commands

        private static int RunCommand(string[] args)
        {
            EnsureConsole();

            if (Has(args, "--open-panel", "--sound", "--panel"))
            {
                AudioManager.OpenSoundPanel();
                return 0;
            }

            var settings = AppSettings.Load();
            using (var manager = new AudioManager())
            {
                if (Has(args, "--list", "-l", "--devices"))
                {
                    AudioCatalog catalog = AudioCatalog.Load(manager, settings);
                    WriteLine(catalog.Describe(Has(args, "--all", "-a")));
                    if (!manager.NotificationsActive) manager.StartNotifications();
                    return 0;
                }

                if (Has(args, "--status", "--current", "--who"))
                {
                    AudioCatalog catalog = AudioCatalog.Load(manager, settings);
                    WriteLine("По умолчанию: " + (catalog.DefaultName ?? "не определён"));
                    WriteLine("Активных выходов: " + catalog.ActiveUsable.Count);
                    AudioDevice headphones = catalog.BestHeadphones();
                    WriteLine("Наушники: " + (headphones == null ? "не найдены" : headphones.Name));
                    AudioDevice speakers = catalog.BestSpeakers();
                    WriteLine("Динамики: " + (speakers == null ? "не найдены" : speakers.Name));
                    WriteLine("Горячая клавиша: " + settings.Hotkey);
                    if (catalog.LikelySharedJack) WriteLine("Примечание: физический выход один (общий разъём 3.5 мм).");
                    return 0;
                }

                if (Has(args, "--auto"))
                {
                    string value = Value(args, "--auto");
                    bool enabled = string.Equals(value, "on", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                    settings.AutoSwitch = enabled;
                    settings.Save();
                    WriteLine("Автопереключение при подключении: " + (enabled ? "включено" : "выключено"));
                    return 0;
                }

                string query = Value(args, "--set");
                if (query != null) return SetByQuery(manager, settings, query);

                string pinSpeakers = Value(args, "--pin-speakers");
                if (pinSpeakers != null) return Pin(manager, settings, pinSpeakers, true);

                string pinHeadphones = Value(args, "--pin-headphones");
                if (pinHeadphones != null) return Pin(manager, settings, pinHeadphones, false);

                if (Has(args, "--cycle")) return ForwardOrRun("cycle", manager, settings, SwitchTarget.Next);

                if (Has(args, "--next", "--toggle", "-t")) return ForwardOrRun("toggle", manager, settings, SwitchTarget.Next);

                if (Has(args, "--speakers", "-s")) return ForwardOrRun("speakers", manager, settings, SwitchTarget.Speakers);

                if (Has(args, "--headphones", "-e", "--earphones")) return ForwardOrRun("headphones", manager, settings, SwitchTarget.Headphones);

                EnsureConsole();
                WriteLine("Неизвестная команда: " + string.Join(" ", args));
                PrintHelp();
                return 2;
            }
        }

        private static int ForwardOrRun(string remoteCommand, AudioManager manager, AppSettings settings, SwitchTarget target)
        {
            string reply;
            if (TrayIpc.TrySend(remoteCommand, out reply))
            {
                WriteLine(reply.Replace("\n", Environment.NewLine));
                return reply.StartsWith("ERR", StringComparison.Ordinal) ? 1 : 0;
            }

            SwitchOutcome outcome = Switcher.Apply(manager, settings, target);
            WriteLine(outcome.Message);
            return outcome.Success ? 0 : 1;
        }

        private static int SetByQuery(AudioManager manager, AppSettings settings, string query)
        {
            AudioCatalog catalog = AudioCatalog.Load(manager, settings);
            List<AudioDevice> ordered = catalog.Devices.Where(d => d.Active || d.Disabled)
                .OrderBy(d => d.GroupOrder).ThenByDescending(d => d.Score).ToList();

            AudioDevice device = null;
            int index;
            if (int.TryParse(query, out index) && index >= 1 && index <= ordered.Count) device = ordered[index - 1];
            if (device == null)
            {
                device = catalog.Devices.Where(d => d.Active)
                    .OrderBy(d => d.GroupOrder).ThenByDescending(d => d.Score)
                    .FirstOrDefault(d => d.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            if (device == null)
            {
                device = catalog.Devices.Where(d => d.Active)
                    .OrderBy(d => d.GroupOrder).ThenByDescending(d => d.Score)
                    .FirstOrDefault(d => (d.Name + " " + d.Description).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            if (device == null)
            {
                WriteLine("Устройство не найдено по запросу «" + query + "». Список: --list");
                return 1;
            }
            if (!device.Active)
            {
                WriteLine("«" + device.Name + "» " + device.StateLabel + " — переключение отменено.");
                return 1;
            }

            string error;
            if (!manager.SetDefault(device.Id, out error))
            {
                WriteLine("Не удалось: " + error);
                return 1;
            }
            WriteLine("Звук переключён на: " + device.Name);
            return 0;
        }

        private static int Pin(AudioManager manager, AppSettings settings, string query, bool speakers)
        {
            AudioCatalog catalog = AudioCatalog.Load(manager, settings);
            List<AudioDevice> ordered = catalog.Devices.Where(d => d.Active || d.Disabled)
                .OrderBy(d => d.GroupOrder).ThenByDescending(d => d.Score).ToList();

            AudioDevice device = null;
            int index;
            if (int.TryParse(query, out index) && index >= 1 && index <= ordered.Count) device = ordered[index - 1];
            if (device == null) device = ordered.FirstOrDefault(d => d.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            if (device == null)
            {
                WriteLine("Устройство не найдено по запросу «" + query + "».");
                return 1;
            }

            if (speakers) { settings.SpeakersId = device.Id; settings.SpeakersName = device.Name; }
            else { settings.HeadphonesId = device.Id; settings.HeadphonesName = device.Name; }
            settings.Save();
            WriteLine("Закреплено как " + (speakers ? "динамики" : "наушники") + ": " + device.Name);
            return 0;
        }

        #endregion

        #region Helpers

        internal static bool Has(string[] args, params string[] names)
        {
            for (int i = 0; i < args.Length; i++)
            {
                for (int j = 0; j < names.Length; j++)
                {
                    if (string.Equals(args[i], names[j], StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        internal static string Value(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal)) return args[i + 1];
                    return string.Empty;
                }
                if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return args[i].Substring(name.Length + 1);
                }
            }
            return null;
        }

        internal static void EnsureConsole()
        {
            if (_consoleReady) return;
            _consoleReady = true;
            try
            {
                if (Native.GetConsoleWindow() == IntPtr.Zero) Native.AttachConsole(Native.AttachParentProcess);
                var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                stdout.AutoFlush = true;
                Console.SetOut(stdout);
                var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false));
                stderr.AutoFlush = true;
                Console.SetError(stderr);
            }
            catch (Exception) { }
        }

        internal static void WriteLine(string text)
        {
            EnsureConsole();
            try { Console.Out.WriteLine(text); } catch (Exception) { }
            if (!string.IsNullOrEmpty(text) && !text.StartsWith("  ", StringComparison.Ordinal)) Log.Write(text);
        }

        private static void PrintHelp()
        {
            WriteLine("Universal Sound Toggle " + Version + " — переключение устройств вывода звука на любом ПК.");
            WriteLine("");
            WriteLine("  (без аргументов)      запустить значок в трее + глобальная горячая клавиша");
            WriteLine("  --list, -l            показать все устройства вывода");
            WriteLine("  --status              краткое состояние: что играет, какие наушники/динамики найдены");
            WriteLine("  --toggle, --next, -t  переключить звук на следующее устройство");
            WriteLine("  --speakers, -s        вернуть звук на динамики");
            WriteLine("  --headphones, -e      переключить на наушники/гарнитуру");
            WriteLine("  --set <номер|имя>     сделать устройство основным");
            WriteLine("  --pin-speakers <q>    закрепить устройство за кнопкой «динамики»");
            WriteLine("  --pin-headphones <q>  закрепить устройство за кнопкой «наушники»");
            WriteLine("  --auto on|off         автопереключение при подключении наушников");
            WriteLine("  --open-panel          открыть системное окно «Звук»");
            WriteLine("  --tray                запустить только значок в трее");
            WriteLine("  --version, --help");
        }

        #endregion
    }
}