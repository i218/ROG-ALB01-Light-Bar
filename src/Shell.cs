// Отдельный запуск LightBar: окно с панелью ламп, иконка в трее, автозапуск, язык, локальный API.
// Внутри хаба этого файла нет в работе: там окно, трей, автозапуск и API — хаба (см. HubModule.cs). C# 5.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LightBar
{
    // ===================================================================== автозапуск
    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "LightBarControl";

        static string Command { get { return "\"" + Application.ExecutablePath + "\" /tray"; } }

        public static void Apply(bool enabled)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enabled) { if (!string.Equals(k.GetValue(ValueName) as string, Command)) k.SetValue(ValueName, Command); }
                    else if (k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
                }
            }
            catch (Exception ex) { MessageBox.Show(L.T("Не удалось изменить автозапуск: ", "Could not change autostart: ") + ex.Message, "LightBar"); }
        }
    }

    // ===================================================================== главное окно
    public class MainForm : Form
    {
        readonly AppSettings settings;
        readonly LampController lamp;
        readonly LampPanel panel;
        readonly SystemWatch watch;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        readonly Icon iconOn = AppIcon.Create(true), iconOff = AppIcon.Create(false);

        CheckBox chkTray, chkAutostart, chkApi;
        NumericUpDown numPort;
        ComboBox cmbLang;
        Label lblApi;
        readonly ApiServer api;
        readonly System.Windows.Forms.Timer apiTimer = new System.Windows.Forms.Timer();
        bool apiInactive;

        bool updatingUi, exiting;
        readonly bool startHidden;
        readonly List<Control> shellControls = new List<Control>();

        public MainForm(AppSettings s, bool startInTray)
        {
            settings = s;
            startHidden = startInTray;
            lamp = new LampController(s);
            panel = new LampPanel(s, lamp) { Left = 0, Top = 0 };
            panel.LightChanged += delegate { UpdateTrayIcon(); };
            Controls.Add(panel);
            watch = new SystemWatch(lamp);

            // API слушает только копия того, кто за компьютером: порт один на всех пользователей Windows.
            // Раз в 5 секунд — повторная попытка, если порт ещё держит копия, которая только что ушла в фон.
            api = new ApiServer(new ApiHandler(lamp, this).Handle);
            apiTimer.Interval = 5000;
            apiTimer.Tick += delegate { if (lamp.Inactive != apiInactive || (!lamp.Inactive && settings.ApiEnabled && !api.Running)) UpdateApi(); };
            apiTimer.Start();

            Text = "LightBar — ROG Aura Monitor Light Bar";
            Icon = iconOn;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            BuildShellUi();
            BuildTray();
        }

        // ---------------- построение ----------------
        /// <summary>Настройки программы под панелью ламп: трей, автозапуск, язык, API.</summary>
        void BuildShellUi()
        {
            foreach (Control c in shellControls) { Controls.Remove(c); c.Dispose(); }
            shellControls.Clear();

            int y = panel.Bottom;
            GroupBox gApp = Group(L.T("Программа", "Program"), ref y, 104);
            chkTray = LampPanel.Check(gApp, L.T("Иконка в трее (крестик сворачивает в трей)", "Tray icon (the close button minimizes to the tray)"), 22, settings.TrayEnabled);
            chkAutostart = LampPanel.Check(gApp, L.T("Запускать вместе с Windows", "Start with Windows"), 44, settings.StartWithWindows);
            gApp.Controls.Add(new Label { Text = L.T("Язык:", "Language:"), Left = 12, Top = 74, Width = 70 });
            cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 84, Top = 70, Width = 160 };
            foreach (string l in L.Settings) cmbLang.Items.Add(L.SettingName(l));
            cmbLang.SelectedIndex = Math.Max(0, Array.IndexOf(L.Settings, settings.Language));
            cmbLang.SelectedIndexChanged += delegate { if (!updatingUi) OnLanguageUi(); };
            gApp.Controls.Add(cmbLang);

            GroupBox gApi = Group("API", ref y, 78);
            chkApi = LampPanel.Check(gApi, L.T("Локальный API: http://127.0.0.1:", "Local API: http://127.0.0.1:"), 22, settings.ApiEnabled);
            chkApi.Width = 200;
            numPort = new NumericUpDown { Left = 214, Top = 22, Width = 70, Minimum = 1024, Maximum = 65535, Value = settings.ApiPort };
            gApi.Controls.Add(numPort);
            Button btnKeys = new Button { Text = L.T("Ключи…", "Keys…"), Left = 312, Top = 21, Width = 100 };
            btnKeys.Click += delegate { using (KeysForm f = new KeysForm(settings, delegate { UpdateApi(); })) f.ShowDialog(this); };
            gApi.Controls.Add(btnKeys);
            lblApi = new Label { Left = 12, Top = 52, Width = 400, ForeColor = SystemColors.GrayText };
            gApi.Controls.Add(lblApi);

            EventHandler onSet = delegate { if (!updatingUi) OnSettingsUi(); };
            chkTray.CheckedChanged += onSet; chkAutostart.CheckedChanged += onSet;
            chkApi.CheckedChanged += onSet; numPort.ValueChanged += onSet;

            ClientSize = new Size(440, y + 2);
        }

        GroupBox Group(string title, ref int y, int h)
        {
            GroupBox g = new GroupBox { Text = title, Left = 10, Top = y, Width = 420, Height = h };
            Controls.Add(g);
            shellControls.Add(g);
            y += h + 8;
            return g;
        }

        /// <summary>Пересобрать окно на текущем языке: элементы создаются заново, лампам ничего не отправляется.</summary>
        void RebuildUi()
        {
            SuspendLayout();
            try
            {
                updatingUi = true;
                try { panel.RebuildUi(); BuildShellUi(); } finally { updatingUi = false; }
                RebuildTrayMenu();
                UpdateApi();
            }
            finally { ResumeLayout(); }
        }

        void OnLanguageUi()
        {
            if (cmbLang.SelectedIndex < 0) return;
            string lang = L.Settings[cmbLang.SelectedIndex];
            if (lang == settings.Language) return;
            settings.Language = lang;
            settings.Save();
            L.Set(lang);
            // пересобрать после выхода из обработчика: список, в котором сейчас выбирают, тоже пересоздаётся
            BeginInvoke((MethodInvoker)delegate { RebuildUi(); lamp.LanguageChanged(); });
        }

        // ---------------- трей ----------------
        void BuildTray()
        {
            tray.Text = "LightBar";
            tray.Icon = iconOn;
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += delegate { ShowMain(); };
            tray.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMain(); };
            trayMenu.Opening += delegate { RebuildTrayMenu(); };
            tray.Visible = settings.TrayEnabled;
            RebuildTrayMenu();
        }

        void RebuildTrayMenu()
        {
            trayMenu.Items.Clear();
            ToolStripMenuItem open = new ToolStripMenuItem(L.T("Открыть", "Open"), null, delegate { ShowMain(); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            trayMenu.Items.Add(open);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.AddRange(panel.TrayItems());
            ToolStripMenuItem langMenu = new ToolStripMenuItem(L.T("Язык", "Language"));
            for (int i = 0; i < L.Settings.Length; i++)
            {
                int ii = i;
                langMenu.DropDownItems.Add(new ToolStripMenuItem(L.SettingName(L.Settings[i]), null, delegate { cmbLang.SelectedIndex = ii; }) { Checked = settings.Language == L.Settings[i] });
            }
            trayMenu.Items.Add(langMenu);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem(L.T("Выход", "Exit"), null, delegate { ExitApp(); }));
        }

        void UpdateTrayIcon()
        {
            tray.Icon = panel.IsDark ? iconOff : iconOn;
            tray.Text = panel.TrayText;
        }

        // ---------------- жизненный цикл ----------------
        protected override void SetVisibleCore(bool value)
        {
            // при старте с /tray и включённым треем окно не показываем
            if (startHidden && !IsHandleCreated && settings.TrayEnabled)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((MethodInvoker)delegate
            {
                if (settings.StartWithWindows) Autostart.Apply(true);   // обновить путь, если exe переместили
                lamp.Connect();
                lamp.RestoreAfterShutdown();   // свет, погашенный при прошлом выключении ПК
                UpdateApi();
                if (startHidden && !settings.TrayEnabled) WindowState = FormWindowState.Minimized;
            });
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (lamp.Connected) panel.RefreshFromLamp();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && settings.TrayEnabled && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            watch.Dispose();
            apiTimer.Stop();
            api.Stop();
            lamp.Close();
            tray.Visible = false;
            tray.Dispose();
            base.OnFormClosed(e);
        }

        public void ShowMain()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        /// <summary>Закрыть программу совсем (пункт «Выход» или просьба хаба отдать лампы).</summary>
        public void ExitApp()
        {
            exiting = true;
            Close();
        }

        // ---------------- настройки программы ----------------
        void OnSettingsUi()
        {
            bool autostartChanged = settings.StartWithWindows != chkAutostart.Checked;
            settings.TrayEnabled = chkTray.Checked;
            settings.StartWithWindows = chkAutostart.Checked;
            settings.ApiEnabled = chkApi.Checked;
            settings.ApiPort = (int)numPort.Value;
            settings.Save();
            tray.Visible = settings.TrayEnabled;
            if (autostartChanged) Autostart.Apply(settings.StartWithWindows);
            UpdateApi();
        }

        void UpdateApi()
        {
            api.SetKeys(settings.ApiKeys);
            apiInactive = lamp.Inactive;
            if (!settings.ApiEnabled)
            {
                api.Stop();
                lblApi.Text = L.T("API выключен", "API is off");
            }
            else if (lamp.Inactive)
            {
                api.Stop();
                lblApi.Text = L.T("API остановлен: за компьютером другой пользователь, порт отдан его копии", "API stopped: another user is at the PC, the port is left to their copy");
            }
            else
            {
                if (!api.Running || api.Port != settings.ApiPort) api.Start(settings.ApiPort);
                if (!api.Running) lblApi.Text = L.T("Не удалось запустить API: ", "Could not start the API: ") + api.LastError;
                else if (settings.ApiKeys.Count == 0) lblApi.Text = L.T("API работает, но ключей нет: все запросы отклоняются", "API is running, but there are no keys: every request is rejected");
                else lblApi.Text = string.Format(L.T("Работает: http://127.0.0.1:{0}/api · ключей: {1}", "Running: http://127.0.0.1:{0}/api · keys: {1}"), api.Port, settings.ApiKeys.Count);
            }
        }
    }
}
