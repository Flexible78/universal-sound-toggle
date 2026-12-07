using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Ust
{
    /// <summary>Single settings window: pick devices, pin them, change the global hotkey.</summary>
    internal sealed class DeviceWindow : Form
    {
        private readonly AudioManager _manager;
        private readonly AppSettings _settings;
        private readonly Action _onChanged;

        private readonly ListBox _deviceList = new ListBox();
        private readonly Label _defaultLabel = new Label();
        private readonly Label _hintLabel = new Label();
        private readonly CheckBox _autoCheck = new CheckBox();
        private readonly CheckBox _notifyCheck = new CheckBox();
        private readonly ComboBox _hotkeyBox = new ComboBox();
        private readonly System.Windows.Forms.Timer _refreshTimer = new System.Windows.Forms.Timer();

        private List<AudioDevice> _shown = new List<AudioDevice>();
        private bool _loading;

        public DeviceWindow(AudioManager manager, AppSettings settings, Action onChanged)
        {
            _manager = manager;
            _settings = settings;
            _onChanged = onChanged;

            Text = "Universal Sound Toggle — устройства звука";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(560, 520);
            ClientSize = new Size(640, 600);
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9.5f);

            BuildLayout();
            LoadSettingsIntoUi();
            ReloadDevices();

            _refreshTimer.Interval = 2000;
            _refreshTimer.Tick += delegate { ReloadDevices(); };
            _refreshTimer.Start();

            Shown += delegate { this.Activate(); };
            Resize += delegate
            {
                int width = Math.Max(240, ClientSize.Width - 48);
                _hintLabel.MaximumSize = new Size(width, 0);
            };
        }

        private void BuildLayout()
        {
            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(16);
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _defaultLabel.AutoSize = false;
            _defaultLabel.Dock = DockStyle.Fill;
            _defaultLabel.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            _defaultLabel.Height = 30;
            root.Controls.Add(_defaultLabel, 0, 0);

            _hintLabel.AutoSize = true;
            _hintLabel.MaximumSize = new Size(560, 0);
            _hintLabel.Margin = new Padding(0, 4, 0, 8);
            _hintLabel.ForeColor = Color.FromArgb(140, 90, 20);
            root.Controls.Add(_hintLabel, 0, 1);

            _deviceList.Dock = DockStyle.Fill;
            _deviceList.IntegralHeight = false;
            _deviceList.DrawMode = DrawMode.OwnerDrawFixed;
            _deviceList.ItemHeight = 42;
            _deviceList.DrawItem += DrawDeviceItem;
            _deviceList.DoubleClick += delegate { ApplySelected(); };
            root.Controls.Add(_deviceList, 0, 2);

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.AutoSize = true;
            buttons.WrapContents = true;
            buttons.Padding = new Padding(0, 8, 0, 8);

            AddButton(buttons, "Сделать основным", delegate { ApplySelected(); });
            AddButton(buttons, "Закрепить за «динамики»", delegate { PinSelected(true); });
            AddButton(buttons, "Закрепить за «наушники»", delegate { PinSelected(false); });
            AddButton(buttons, "«Звук» Windows", delegate { AudioManager.OpenSoundPanel(); });
            root.Controls.Add(buttons, 0, 3);

            var options = new GroupBox();
            options.Text = "Настройки";
            options.Dock = DockStyle.Fill;
            options.AutoSize = true;
            options.Padding = new Padding(10);

            var optionsGrid = new TableLayoutPanel();
            optionsGrid.Dock = DockStyle.Fill;
            optionsGrid.AutoSize = true;
            optionsGrid.ColumnCount = 2;

            _autoCheck.Text = "Автоматически переключать звук при подключении наушников";
            _autoCheck.AutoSize = true;
            _notifyCheck.Text = "Показывать уведомления";
            _notifyCheck.AutoSize = true;

            var hotkeyLabel = new Label();
            hotkeyLabel.Text = "Горячая клавиша:";
            hotkeyLabel.AutoSize = true;
            hotkeyLabel.Margin = new Padding(0, 6, 8, 0);
            _hotkeyBox.DropDownStyle = ComboBoxStyle.DropDown;
            _hotkeyBox.Items.AddRange(HotkeyUtil.Presets.Cast<object>().ToArray());
            _hotkeyBox.Width = 180;

            var hotkeyRow = new FlowLayoutPanel();
            hotkeyRow.AutoSize = true;
            hotkeyRow.WrapContents = false;
            hotkeyRow.Controls.Add(hotkeyLabel);
            hotkeyRow.Controls.Add(_hotkeyBox);

            optionsGrid.Controls.Add(_autoCheck, 0, 0);
            optionsGrid.SetColumnSpan(_autoCheck, 2);
            optionsGrid.Controls.Add(_notifyCheck, 0, 1);
            optionsGrid.SetColumnSpan(_notifyCheck, 2);
            optionsGrid.Controls.Add(hotkeyRow, 0, 2);
            optionsGrid.SetColumnSpan(hotkeyRow, 2);
            options.Controls.Add(optionsGrid);
            root.Controls.Add(options, 0, 4);

            var footer = new FlowLayoutPanel();
            footer.Dock = DockStyle.Fill;
            footer.FlowDirection = FlowDirection.RightToLeft;
            footer.AutoSize = true;
            AddButton(footer, "Готово", delegate { Close(); });
            AddButton(footer, "Переключить", delegate { ToggleNow(); });
            root.Controls.Add(footer, 0, 5);

            Controls.Add(root);

            _autoCheck.CheckedChanged += delegate { SaveOptions(); };
            _notifyCheck.CheckedChanged += delegate { SaveOptions(); };
            _hotkeyBox.TextChanged += delegate { SaveOptions(); };
        }

        private static void AddButton(Control parent, string text, EventHandler onClick)
        {
            var button = new Button();
            button.Text = text;
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.Padding = new Padding(8, 4, 8, 4);
            button.Click += onClick;
            parent.Controls.Add(button);
        }

        private void DrawDeviceItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _shown.Count) return;
            AudioDevice device = _shown[e.Index];

            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color background = selected ? Color.FromArgb(0, 120, 215) : (e.Index % 2 == 0 ? Color.White : Color.FromArgb(248, 248, 248));
            Color foreground = selected ? Color.White : Color.Black;

            using (var brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, e.Bounds);

            var title = device.Name;
            if (device.IsDefault) title += "   ● по умолчанию";
            if (device.IsPinnedSpeakers) title += "   [динамики]";
            if (device.IsPinnedHeadphones) title += "   [наушники]";

            string subtitle = device.KindLabel + " · " + device.StateLabel;
            if (device.IsVirtual) subtitle += " · может добавлять обработку звука";

            using (var font = new Font(e.Font, FontStyle.Bold))
            using (var brush = new SolidBrush(foreground))
            {
                e.Graphics.DrawString(title, font, brush, e.Bounds.Left + 8, e.Bounds.Top + 3);
            }
            using (var brush = new SolidBrush(selected ? Color.FromArgb(220, 235, 250) : Color.FromArgb(96, 96, 96)))
            {
                e.Graphics.DrawString(subtitle, e.Font, brush, e.Bounds.Left + 8, e.Bounds.Top + 22);
            }

            if (selected) ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds);
        }

        private void LoadSettingsIntoUi()
        {
            _loading = true;
            _autoCheck.Checked = _settings.AutoSwitch;
            _notifyCheck.Checked = _settings.Notify;
            _hotkeyBox.Items.Clear();
            _hotkeyBox.Items.AddRange(HotkeyUtil.Presets.Cast<object>().ToArray());
            _hotkeyBox.Text = _settings.Hotkey;
            _loading = false;
        }

        private void SaveOptions()
        {
            if (_loading) return;
            _settings.AutoSwitch = _autoCheck.Checked;
            _settings.Notify = _notifyCheck.Checked;

            string hotkey = (_hotkeyBox.Text ?? string.Empty).Trim();
            int modifiers, virtualKey;
            if (HotkeyUtil.TryParse(hotkey, out modifiers, out virtualKey)) _settings.Hotkey = hotkey;
            else if (!string.IsNullOrEmpty(hotkey)) Log.Write("Ignored invalid hotkey: " + hotkey);

            _settings.Save();
            if (_onChanged != null) _onChanged();
        }

        private void ReloadDevices()
        {
            AudioCatalog catalog = AudioCatalog.Load(_manager, _settings);
            _shown = catalog.Devices.Where(d => d.Active || d.Disabled)
                .OrderBy(d => d.GroupOrder).ThenByDescending(d => d.Score).ToList();

            string selectedId = null;
            if (_deviceList.SelectedIndex >= 0 && _deviceList.SelectedIndex < _shown.Count)
                selectedId = _shown[_deviceList.SelectedIndex].Id;

            _deviceList.BeginUpdate();
            _deviceList.Items.Clear();
            foreach (AudioDevice device in _shown) _deviceList.Items.Add(device.Id);
            _deviceList.EndUpdate();

            int index = selectedId == null ? -1 : _shown.FindIndex(d => string.Equals(d.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) _deviceList.SelectedIndex = index;

            _defaultLabel.Text = "Сейчас звук идёт на: " + (catalog.DefaultName ?? "не определено");
            _hintLabel.Text = catalog.LikelySharedJack
                ? "На этом ПК Windows видит только один физический выход: динамики и разъём 3.5 мм работают через общий тракт (" +
                  "типично для C-Media, ASUS и части ноутбуков). Программно разделить его невозможно — это делает пульт производителя. " +
                  "USB, Bluetooth, HDMI и виртуальные устройства переключаются здесь."
                : string.Empty;
            _hintLabel.Visible = _hintLabel.Text.Length > 0;
        }

        private AudioDevice SelectedDevice()
        {
            if (_deviceList.SelectedIndex < 0 || _deviceList.SelectedIndex >= _shown.Count)
            {
                MessageBox.Show(this, "Выберите устройство в списке.", "Universal Sound Toggle");
                return null;
            }
            return _shown[_deviceList.SelectedIndex];
        }

        private void ApplySelected()
        {
            AudioDevice device = SelectedDevice();
            if (device == null) return;
            if (!device.Active)
            {
                MessageBox.Show(this, "Это устройство сейчас " + device.StateLabel + ". Подключите его или включите в окне «Звук».",
                    "Universal Sound Toggle");
                return;
            }

            string error;
            if (!_manager.SetDefault(device.Id, out error))
            {
                MessageBox.Show(this, "Windows не переключил звук: " + error, "Universal Sound Toggle");
                return;
            }
            _settings.LastManualSwitchUtc = DateTime.UtcNow;
            ReloadDevices();
        }

        private void PinSelected(bool speakers)
        {
            AudioDevice device = SelectedDevice();
            if (device == null) return;
            if (speakers) { _settings.SpeakersId = device.Id; _settings.SpeakersName = device.Name; }
            else { _settings.HeadphonesId = device.Id; _settings.HeadphonesName = device.Name; }
            _settings.Save();
            ReloadDevices();
        }

        private void ToggleNow()
        {
            SwitchOutcome outcome = Switcher.Apply(_manager, _settings, SwitchTarget.Next);
            if (!outcome.Success) MessageBox.Show(this, outcome.Message, "Universal Sound Toggle");
            ReloadDevices();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _refreshTimer.Stop();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            _refreshTimer.Dispose();
        }
    }
}