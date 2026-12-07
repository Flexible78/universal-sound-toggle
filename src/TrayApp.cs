using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Ust
{
    /// <summary>Talks to the already running tray instance so hotkey and CLI never fight each other.</summary>
    internal static class TrayIpc
    {
        public static bool TrySend(string command, out string reply)
        {
            reply = null;
            try
            {
                using (var client = new NamedPipeClientStream(".", Program.PipeName, PipeDirection.InOut, PipeOptions.None))
                {
                    client.Connect(350);
                    using (var writer = new StreamWriter(client))
                    using (var reader = new StreamReader(client))
                    {
                        writer.AutoFlush = true;
                        writer.WriteLine(command);
                        reply = reader.ReadLine();
                        return !string.IsNullOrEmpty(reply);
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Invisible window that only exists to receive WM_HOTKEY and marshal audio callbacks to the UI thread.</summary>
    internal sealed class HotkeyForm : Form
    {
        public const int WmHotkey = 0x0312;
        public event EventHandler HotkeyPressed;

        public HotkeyForm()
        {
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-4000, -4000);
            Size = new Size(1, 1);
            Opacity = 0;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80;
                cp.ExStyle |= 0x08000000;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey)
            {
                EventHandler handler = HotkeyPressed;
                if (handler != null) handler(this, EventArgs.Empty);
                return;
            }
            base.WndProc(ref m);
        }
    }

    internal sealed class TrayController : IDisposable
    {
        private const string RunKeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string RunValueName = "UniversalSoundToggle";

        private readonly AudioManager _manager;
        private AppSettings _settings;
        private NotifyIcon _icon;
        private ContextMenuStrip _menu;
        private HotkeyForm _hotkeyForm;
        private System.Windows.Forms.Timer _debounce;
        private DeviceWindow _window;
        private Thread _pipeThread;
        private HashSet<string> _lastActive;
        private HashSet<string> _lastHeadphones;
        private string _lastDefault;
        private bool _disposed;
        private bool _hotkeyRegistered;

        public TrayController()
        {
            _settings = AppSettings.Load();
            _manager = new AudioManager();
        }

        public void Start()
        {
            CreateIcon();
            CreateHotkeyForm();
            RegisterHotkey();

            _manager.Changed += OnAudioChanged;
            _manager.StartNotifications();

            _debounce = new System.Windows.Forms.Timer();
            _debounce.Interval = 700;
            _debounce.Tick += OnDebounceTick;

            StartPipeServer();
            RefreshState(notify: false);
            Log.Write("Tray started, hotkey " + _settings.Hotkey);
        }

        #region Tray icon and menu

        private void CreateIcon()
        {
            _menu = new ContextMenuStrip();
            _menu.Opening += OnMenuOpening;

            _icon = new NotifyIcon();
            _icon.Icon = DrawIcon();
            _icon.Text = "Universal Sound Toggle";
            _icon.Visible = true;
            _icon.ContextMenuStrip = _menu;
            _icon.DoubleClick += delegate { ShowWindow(); };
            _icon.BalloonTipClicked += delegate { ShowWindow(); };
        }

        private static Icon DrawIcon()
        {
            using (var bitmap = new Bitmap(32, 32))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.Clear(Color.Transparent);
                    using (var pen = new Pen(Color.White, 3.2f))
                    {
                        graphics.DrawArc(pen, 5f, 5f, 22f, 22f, 185f, 170f);
                    }
                    using (var brush = new SolidBrush(Color.White))
                    {
                        graphics.FillEllipse(brush, 3f, 16f, 8f, 12f);
                        graphics.FillEllipse(brush, 21f, 16f, 8f, 12f);
                    }
                }
                IntPtr handle = bitmap.GetHicon();
                Icon icon = (Icon)Icon.FromHandle(handle).Clone();
                DestroyIcon(handle);
                return icon;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        private void OnMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            RebuildMenu();
        }

        private void RebuildMenu()
        {
            _menu.Items.Clear();
            AudioCatalog catalog = AudioCatalog.Load(_manager, _settings);

            var title = new ToolStripMenuItem("Universal Sound Toggle " + Program.Version);
            title.Enabled = false;
            _menu.Items.Add(title);
            _menu.Items.Add(new ToolStripSeparator());

            var toggle = new ToolStripMenuItem("Переключить звук    " + _settings.Hotkey);
            toggle.Font = new Font(toggle.Font, FontStyle.Bold);
            toggle.Click += delegate { Toggle(); };
            _menu.Items.Add(toggle);

            _menu.Items.Add(new ToolStripSeparator());

            var active = catalog.ActiveUsable;
            if (active.Count == 0)
            {
                var none = new ToolStripMenuItem("Нет доступных устройств вывода");
                none.Enabled = false;
                _menu.Items.Add(none);
            }
            foreach (AudioDevice device in active)
            {
                AudioDevice captured = device;
                var item = new ToolStripMenuItem(device.Name + "   [" + device.KindLabel + "]");
                item.Checked = device.IsDefault;
                item.Click += delegate { SwitchTo(captured); };
                _menu.Items.Add(item);
            }

            _menu.Items.Add(new ToolStripSeparator());

            var settingsItem = new ToolStripMenuItem("Устройства и настройки…");
            settingsItem.Click += delegate { ShowWindow(); };
            _menu.Items.Add(settingsItem);

            var auto = new ToolStripMenuItem("Автопереключение при подключении наушников");
            auto.Checked = _settings.AutoSwitch;
            auto.Click += delegate
            {
                _settings.AutoSwitch = !_settings.AutoSwitch;
                _settings.Save();
                RefreshState(notify: false);
            };
            _menu.Items.Add(auto);

            var startup = new ToolStripMenuItem("Запускать при входе в Windows");
            startup.Checked = IsStartupEnabled();
            startup.Click += delegate { SetStartup(!startup.Checked); };
            _menu.Items.Add(startup);

            var panel = new ToolStripMenuItem("Открыть «Звук» Windows");
            panel.Click += delegate { AudioManager.OpenSoundPanel(); };
            _menu.Items.Add(panel);

            if (catalog.LikelySharedJack)
            {
                _menu.Items.Add(new ToolStripSeparator());
                var hint = new ToolStripMenuItem("Один физический выход: динамики и 3.5 мм общие");
                hint.Enabled = false;
                _menu.Items.Add(hint);
            }

            _menu.Items.Add(new ToolStripSeparator());
            var exit = new ToolStripMenuItem("Выход");
            exit.Click += delegate { Exit(); };
            _menu.Items.Add(exit);
        }

        #endregion

        #region Hotkey

        private void CreateHotkeyForm()
        {
            _hotkeyForm = new HotkeyForm();
            _hotkeyForm.HotkeyPressed += delegate { Toggle(); };
            _hotkeyForm.Show();
            _hotkeyForm.Visible = true;
        }

        private void RegisterHotkey()
        {
            if (_hotkeyForm == null) return;
            UnregisterHotkey();

            int modifiers, virtualKey;
            if (!HotkeyUtil.TryParse(_settings.Hotkey, out modifiers, out virtualKey))
            {
                modifiers = HotkeyUtil.ModControl | HotkeyUtil.ModAlt;
                virtualKey = (int)Keys.S;
            }

            _hotkeyRegistered = Native.RegisterHotKey(_hotkeyForm.Handle, 1, modifiers | 0x4000, virtualKey);
            Log.Write("Hotkey " + HotkeyUtil.Describe(modifiers, virtualKey) + " registered: " + _hotkeyRegistered);
            if (!_hotkeyRegistered)
            {
                Notify("Клавиша " + _settings.Hotkey + " занята другой программой. Откройте настройки и выберите другую.");
                Log.Write("Hotkey registration failed for " + _settings.Hotkey);
            }
        }

        private void UnregisterHotkey()
        {
            if (_hotkeyForm == null || !_hotkeyRegistered) return;
            try { Native.UnregisterHotKey(_hotkeyForm.Handle, 1); } catch (Exception) { }
            _hotkeyRegistered = false;
        }

        #endregion

        #region Switching

        private void Toggle()
        {
            try
            {
                AudioCatalog catalog = AudioCatalog.Load(_manager, _settings);
                AudioDevice pinnedSpeakers = UsablePin(catalog, _settings.SpeakersId);
                AudioDevice pinnedHeadphones = UsablePin(catalog, _settings.HeadphonesId);

                SwitchTarget target;
                if (pinnedSpeakers != null && pinnedHeadphones != null &&
                    !string.Equals(pinnedSpeakers.Id, pinnedHeadphones.Id, StringComparison.OrdinalIgnoreCase))
                {
                    bool onHeadphones = string.Equals(catalog.DefaultId, pinnedHeadphones.Id, StringComparison.OrdinalIgnoreCase);
                    target = onHeadphones ? SwitchTarget.Speakers : SwitchTarget.Headphones;
                }
                else
                {
                    target = SwitchTarget.Next;
                }

                SwitchOutcome outcome = Switcher.Apply(_manager, _settings, target);
                Log.Write("Toggle (" + target + "): " + outcome.Message);
                Notify(outcome.Message);
                RefreshState(notify: false);
            }
            catch (Exception ex)
            {
                Log.Write("Toggle failed: " + ex);
                Notify("Не удалось переключить звук: " + ex.Message);
            }
        }

        private static AudioDevice UsablePin(AudioCatalog catalog, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            AudioDevice device = catalog.Find(id);
            if (device == null || !device.Active) return null;
            return device;
        }

        private void SwitchTo(AudioDevice device)
        {
            if (device == null || !device.Active) return;
            string error;
            if (_manager.SetDefault(device.Id, out error))
            {
                _settings.LastManualSwitchUtc = DateTime.UtcNow;
                Notify("Звук переключён на: " + device.Name);
                RefreshState(notify: false);
            }
            else
            {
                Notify("Не удалось переключить: " + error);
            }
        }

        #endregion

        #region Hot plug

        private void OnAudioChanged(object sender, EndpointsChangedEventArgs e)
        {
            HotkeyForm form = _hotkeyForm;
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            try { form.BeginInvoke(new MethodInvoker(RestartDebounce)); }
            catch (Exception) { }
        }

        private void RestartDebounce()
        {
            if (_disposed || _debounce == null) return;
            _debounce.Stop();
            _debounce.Start();
        }

        private void OnDebounceTick(object sender, EventArgs e)
        {
            _debounce.Stop();
            RefreshState(notify: true);
        }

        /// <summary>Re-reads the audio tree, follows hot plug events and keeps the tray in sync.</summary>
        private void RefreshState(bool notify)
        {
            try
            {
                AudioCatalog catalog = AudioCatalog.Load(_manager, _settings);

                var active = new HashSet<string>(catalog.ActiveUsable.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
                var headphones = new HashSet<string>(
                    catalog.ActiveUsable.Where(d => d.Kind == OutputKind.Headphones || d.Kind == OutputKind.Headset).Select(d => d.Id),
                    StringComparer.OrdinalIgnoreCase);

                bool firstRun = _lastActive == null;
                HashSet<string> previousHeadphones = _lastHeadphones;
                string previousDefault = _lastDefault;

                _lastActive = active;
                _lastHeadphones = headphones;
                _lastDefault = catalog.DefaultId;

                UpdateTray(catalog);

                if (!notify || firstRun || !_settings.AutoSwitch) return;
                if ((DateTime.UtcNow - _settings.LastManualSwitchUtc).TotalSeconds < 8) return;

                AudioDevice bestHeadphones = catalog.BestHeadphones();
                AudioDevice bestSpeakers = catalog.BestSpeakers();

                // 1. Freshly connected headphones win - that is what people expect.
                if (bestHeadphones != null && !bestHeadphones.IsDefault && previousHeadphones != null &&
                    !previousHeadphones.Contains(bestHeadphones.Id))
                {
                    SwitchOutcome outcome = Switcher.Apply(_manager, _settings, SwitchTarget.Headphones);
                    if (outcome.Success)
                    {
                        Notify("Наушники подключены — " + outcome.Device.Name);
                        _lastDefault = outcome.Device.Id;
                    }
                    return;
                }

                // 2. Headphones unplugged: fall back to the speakers.
                if (bestHeadphones == null && previousHeadphones != null && previousHeadphones.Count > 0 &&
                    previousDefault != null && previousHeadphones.Contains(previousDefault))
                {
                    if (bestSpeakers != null && !bestSpeakers.IsDefault)
                    {
                        SwitchOutcome outcome = Switcher.Apply(_manager, _settings, SwitchTarget.Speakers);
                        if (outcome.Success)
                        {
                            Notify("Наушники отключены — " + outcome.Device.Name);
                            _lastDefault = outcome.Device.Id;
                        }
                    }
                    return;
                }

                // 3. Whatever was playing disappeared (USB dongle pulled, Bluetooth off).
                if (previousDefault != null && !active.Contains(previousDefault) && bestSpeakers != null &&
                    !bestSpeakers.IsDefault)
                {
                    SwitchOutcome outcome = Switcher.Apply(_manager, _settings, SwitchTarget.Speakers);
                    if (outcome.Success)
                    {
                        Notify("Устройство отключено — " + outcome.Device.Name);
                        _lastDefault = outcome.Device.Id;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("RefreshState failed: " + ex);
            }
        }

        private void UpdateTray(AudioCatalog catalog)
        {
            if (_icon == null) return;
            string name = catalog.DefaultName ?? "нет устройства";
            string tooltip = "Звук: " + name;
            if (tooltip.Length > 63) tooltip = tooltip.Substring(0, 60) + "…";
            try { _icon.Text = tooltip; } catch (Exception) { }
        }

        #endregion

        #region Notifications, window, startup

        private void Notify(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            if (_settings.Notify && _icon != null)
            {
                try { _icon.ShowBalloonTip(2500, "Universal Sound Toggle", message, ToolTipIcon.Info); }
                catch (Exception) { }
            }
        }

        private void ShowWindow()
        {
            if (_window == null || _window.IsDisposed)
            {
                _window = new DeviceWindow(_manager, _settings, OnSettingsChanged);
            }
            _window.Show();
            if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
            _window.Activate();
        }

        private void OnSettingsChanged()
        {
            _settings.Save();
            RegisterHotkey();
            RefreshState(notify: false);
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                {
                    if (key == null) return false;
                    object value = key.GetValue(RunValueName);
                    return value != null;
                }
            }
            catch (Exception) { return false; }
        }

        private static void SetStartup(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null) return;
                    if (enabled) key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\" --tray");
                    else key.DeleteValue(RunValueName, false);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Could not change startup registration: " + ex.Message);
            }
        }

        #endregion

        #region IPC

        private void StartPipeServer()
        {
            _pipeThread = new Thread(PipeLoop);
            _pipeThread.IsBackground = true;
            _pipeThread.Name = "ust-ipc";
            _pipeThread.Start();
        }

        private void PipeLoop()
        {
            while (!_disposed)
            {
                try
                {
                    using (var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.None))
                    {
                        server.WaitForConnection();
                        using (var reader = new StreamReader(server))
                        using (var writer = new StreamWriter(server))
                        {
                            writer.AutoFlush = true;
                            string command = reader.ReadLine();
                            string reply = HandleRemote(command);
                            writer.WriteLine(reply);
                        }
                    }
                }
                catch (Exception)
                {
                    if (_disposed) return;
                    Thread.Sleep(250);
                }
            }
        }

        private string HandleRemote(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return "ERR empty command";
            string result = null;
            HotkeyForm form = _hotkeyForm;
            if (form == null || !form.IsHandleCreated) return "ERR not ready";
            try
            {
                form.Invoke((MethodInvoker)delegate { result = ExecuteRemote(command.Trim().ToLowerInvariant()); });
            }
            catch (Exception ex)
            {
                return "ERR " + ex.Message;
            }
            return result ?? "ERR no reply";
        }

        private string ExecuteRemote(string command)
        {
            try
            {
                switch (command)
                {
                    case "toggle":
                    case "next":
                        Toggle();
                        return "OK " + (AudioCatalog.Load(_manager, _settings).DefaultName ?? "switched");
                    case "speakers":
                    case "headphones":
                        {
                            SwitchTarget target = command == "speakers" ? SwitchTarget.Speakers : SwitchTarget.Headphones;
                            SwitchOutcome outcome = Switcher.Apply(_manager, _settings, target);
                            Notify(outcome.Message);
                            RefreshState(notify: false);
                            return (outcome.Success ? "OK " : "ERR ") + outcome.Message;
                        }
                    case "show":
                        ShowWindow();
                        return "OK shown";
                    case "list":
                        return "OK " + AudioCatalog.Load(_manager, _settings).Describe(false);
                    case "refresh":
                        RefreshState(notify: false);
                        return "OK refreshed";
                    default:
                        return "ERR unknown command: " + command;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Remote command failed: " + ex);
                return "ERR " + ex.Message;
            }
        }

        #endregion

        private void Exit()
        {
            Dispose();
            Application.Exit();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            UnregisterHotkey();
            if (_debounce != null) { _debounce.Dispose(); _debounce = null; }
            if (_icon != null) { _icon.Visible = false; _icon.Dispose(); _icon = null; }
            if (_menu != null) { _menu.Dispose(); _menu = null; }
            if (_hotkeyForm != null)
            {
                _hotkeyForm.HotkeyPressed -= delegate { };
                try { _hotkeyForm.Close(); _hotkeyForm.Dispose(); } catch (Exception) { }
                _hotkeyForm = null;
            }
            if (_window != null && !_window.IsDisposed) _window.Dispose();

            _manager.Changed -= OnAudioChanged;
            _manager.Dispose();
        }
    }
}