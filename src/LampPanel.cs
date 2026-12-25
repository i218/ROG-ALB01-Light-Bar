// Панель управления лампами: выбор лампы, белый свет, RGB, пресеты, автоматика, кнопки и статус.
// Одна и та же панель стоит в отдельном окне LightBar (Shell.cs) и во вкладке хаба (HubModule.cs).
// Трей, автозапуск, язык и API к панели не относятся: ими владеет тот, кто её показывает. C# 5.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace LightBar
{
    public class LampPanel : UserControl
    {
        readonly AppSettings settings;
        readonly LampController lamp;

        TrackBar trkBright, trkKelvin;
        Label lblBright, lblKelvin, lblStatus;
        ComboBox cmbEffect, cmbPreset, cmbLamp;
        // серийные номера пунктов cmbLamp ("" — все лампы) и то, из чего список построен
        readonly List<string> lampChoices = new List<string>();
        string lampListKey;
        Button btnColor, btnPower;
        Panel pnlSwatch;
        CheckBox chkOffLock, chkOffSleep, chkOffShutdown, chkFade;
        NumericUpDown numFade;

        Color rgbColor = Color.Red;
        bool updatingUi;
        readonly System.Windows.Forms.Timer whiteTimer = new System.Windows.Forms.Timer();

        /// <summary>Лампа погасла или загорелась, сменился статус: пора обновить иконку и подсказку трея.</summary>
        public event EventHandler LightChanged;
        /// <summary>Пользователь поменял настройку панели (уже сохранена в settings.json).</summary>
        public event EventHandler SettingsChanged;

        /// <summary>Лампа погашена (по последнему чтению или по ползункам).</summary>
        public bool IsDark { get; private set; }
        /// <summary>Подсказка для иконки в трее, не длиннее 63 символов.</summary>
        public string TrayText { get; private set; }

        static readonly RgbEffect[] EffectOrder = { RgbEffect.Off, RgbEffect.Static, RgbEffect.Breath, RgbEffect.Strobe, RgbEffect.Cycle, RgbEffect.Rainbow };
        static string[] EffectNames
        {
            get
            {
                return new[] { L.T("Выкл", "Off"), L.T("Статичный цвет", "Static color"), L.T("Дыхание", "Breathing"),
                               L.T("Стробоскоп", "Strobe"), L.T("Цикл цветов", "Color cycle"), L.T("Радуга", "Rainbow") };
            }
        }

        public LampPanel(AppSettings s, LampController lamp)
        {
            settings = s;
            this.lamp = lamp;
            TrayText = "LightBar";
            Font = new Font("Segoe UI", 9f);
            lamp.Changed += delegate { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)RefreshFromLamp); };
            whiteTimer.Interval = 60;
            whiteTimer.Tick += delegate { whiteTimer.Stop(); SendWhite(); };
            Width = 440;
            BuildUi();
        }

        public LampController Lamp { get { return lamp; } }

        // Пока окна панели нет (в хабе — вкладка ещё не открывалась), обновления из lamp.Changed
        // пропускаются; при создании окна панель догоняет текущее состояние ламп.
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RefreshFromLamp();
        }

        // ---------------- построение ----------------
        /// <summary>Пересобрать панель на текущем языке: элементы создаются заново, лампам ничего не отправляется.</summary>
        public void RebuildUi()
        {
            SuspendLayout();
            try
            {
                Control[] old = new Control[Controls.Count];
                Controls.CopyTo(old, 0);
                Controls.Clear();
                foreach (Control c in old) c.Dispose();
                lampListKey = null;   // список ламп заполнится заново на новом языке
                updatingUi = true;
                try { BuildUi(); } finally { updatingUi = false; }
                RefreshFromLamp();
            }
            finally { ResumeLayout(); }
        }

        void BuildUi()
        {
            int y = 10;
            Controls.Add(new Label { Text = L.T("Лампа", "Lamp"), Left = 22, Top = y + 4, Width = 76 });
            cmbLamp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 110, Top = y, Width = 320 };
            cmbLamp.SelectedIndexChanged += delegate { if (!updatingUi) OnLampSelected(); };
            Controls.Add(cmbLamp);
            y += 32;

            GroupBox gWhite = Group(L.T("Белый свет", "White light"), ref y, 112);
            trkBright = Track(gWhite, 22, 0, 100, 10, 1, 10);
            lblBright = Value(gWhite, 22);
            Caption(gWhite, L.T("Яркость", "Brightness"), 22);
            trkKelvin = Track(gWhite, 64, LightBarDevice.MinKelvin, LightBarDevice.MaxKelvin, 500, 50, 500);
            lblKelvin = Value(gWhite, 64);
            Caption(gWhite, L.T("Температура", "Temperature"), 64);
            trkBright.ValueChanged += delegate { OnWhiteSlider(); };
            trkKelvin.ValueChanged += delegate { OnWhiteSlider(); };

            GroupBox gRgb = Group(L.T("RGB-подсветка", "RGB lighting"), ref y, 64);
            Caption(gRgb, L.T("Эффект", "Effect"), 24);
            cmbEffect = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 100, Top = 24, Width = 170 };
            cmbEffect.Items.AddRange(EffectNames);
            cmbEffect.SelectedIndexChanged += delegate { if (!updatingUi) SendRgb(); };
            gRgb.Controls.Add(cmbEffect);
            pnlSwatch = new Panel { Left = 282, Top = 25, Width = 22, Height = 22, BorderStyle = BorderStyle.FixedSingle, BackColor = rgbColor };
            gRgb.Controls.Add(pnlSwatch);
            btnColor = new Button { Text = L.T("Цвет…", "Color…"), Left = 312, Top = 23, Width = 100 };
            btnColor.Click += delegate { PickColor(); };
            gRgb.Controls.Add(btnColor);

            GroupBox gPreset = Group(L.T("Пресеты", "Presets"), ref y, 64);
            cmbPreset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 12, Top = 24, Width = 150 };
            gPreset.Controls.Add(cmbPreset);
            Button btnApply = SmallButton(gPreset, L.T("Применить", "Apply"), 170, 24);
            btnApply.Click += delegate { ApplySelectedPreset(); };
            Button btnSave = SmallButton(gPreset, L.T("Сохранить…", "Save…"), 252, 24);
            btnSave.Click += delegate { SavePreset(); };
            Button btnDel = SmallButton(gPreset, L.T("Удалить", "Delete"), 334, 24);
            btnDel.Click += delegate { DeletePreset(); };
            cmbPreset.DoubleClick += delegate { ApplySelectedPreset(); };

            GroupBox gAuto = Group(L.T("Автоматика", "Automation"), ref y, 126);
            chkOffLock = Check(gAuto, L.T("Гасить лампу при блокировке ПК", "Turn the lamp off when the PC is locked"), 22, settings.OffOnLock);
            chkOffSleep = Check(gAuto, L.T("Гасить лампу при сне ПК", "Turn the lamp off when the PC sleeps"), 44, settings.OffOnSleep);
            chkOffShutdown = Check(gAuto, L.T("Гасить лампу при выключении и перезагрузке ПК", "Turn the lamp off on PC shutdown and restart"), 66, settings.OffOnShutdown);
            chkFade = Check(gAuto, L.T("Плавное включение и выключение, мс:", "Smooth on and off, ms:"), 88, settings.FadeEnabled);
            chkFade.Width = 250;
            numFade = new NumericUpDown { Left = 266, Top = 88, Width = 70, Minimum = 50, Maximum = 3000, Increment = 50,
                                          Value = Math.Max(50, Math.Min(3000, settings.FadeMs)), Enabled = settings.FadeEnabled };
            gAuto.Controls.Add(numFade);
            EventHandler onSet = delegate { OnSettingsUi(); };
            chkOffLock.CheckedChanged += onSet; chkOffSleep.CheckedChanged += onSet; chkOffShutdown.CheckedChanged += onSet;
            chkFade.CheckedChanged += onSet; numFade.ValueChanged += onSet;

            btnPower = new Button { Text = PowerText(false), Left = 10, Top = y + 4, Width = 160, Height = 30 };
            btnPower.Click += delegate { lamp.TogglePower(); };
            Controls.Add(btnPower);
            Button btnRefresh = new Button { Text = L.T("Обновить", "Refresh"), Left = 180, Top = y + 4, Width = 90, Height = 30 };
            btnRefresh.Click += delegate { if (!lamp.Connected) lamp.Connect(); else RefreshFromLamp(); };
            Controls.Add(btnRefresh);
            lblStatus = new Label { Left = 10, Top = y + 42, Width = 420, Height = 36, ForeColor = SystemColors.GrayText };
            Controls.Add(lblStatus);
            Height = y + 82;

            RebuildPresetList();
        }

        GroupBox Group(string title, ref int y, int h)
        {
            GroupBox g = new GroupBox { Text = title, Left = 10, Top = y, Width = 420, Height = h };
            Controls.Add(g);
            y += h + 8;
            return g;
        }
        static void Caption(Control parent, string text, int top)
        {
            parent.Controls.Add(new Label { Text = text, Left = 12, Top = top + 4, Width = 86 });
        }
        static Label Value(Control parent, int top)
        {
            Label l = new Label { Left = 352, Top = top + 4, Width = 60, TextAlign = ContentAlignment.TopRight };
            parent.Controls.Add(l);
            return l;
        }
        static TrackBar Track(Control parent, int top, int min, int max, int tick, int small, int large)
        {
            TrackBar t = new TrackBar { Left = 96, Top = top, Width = 256, Minimum = min, Maximum = max, TickFrequency = tick, SmallChange = small, LargeChange = large, AutoSize = false, Height = 34 };
            parent.Controls.Add(t);
            return t;
        }
        static Button SmallButton(Control parent, string text, int left, int top)
        {
            Button b = new Button { Text = text, Left = left, Top = top - 1, Width = 78 };
            parent.Controls.Add(b);
            return b;
        }
        internal static CheckBox Check(Control parent, string text, int top, bool value)
        {
            CheckBox c = new CheckBox { Text = text, Left = 12, Top = top, Width = 396, Checked = value };
            parent.Controls.Add(c);
            return c;
        }

        // ---------------- пункты меню трея ----------------
        /// <summary>Пункты лампы для меню трея: вкл/выкл, пресеты, выбор лампы, галочки автоматики.
        /// Строятся заново при каждом открытии меню. Без «Открыть», «Язык» и «Выход» — их добавляет владелец трея.</summary>
        public ToolStripItem[] TrayItems()
        {
            List<ToolStripItem> items = new List<ToolStripItem>();
            bool dark = lamp.Connected && lamp.IsLampDark();
            items.Add(new ToolStripMenuItem(PowerText(dark), null, delegate { lamp.TogglePower(); }) { Enabled = lamp.Connected });
            ToolStripMenuItem presets = new ToolStripMenuItem(L.T("Пресеты", "Presets")) { Enabled = lamp.Connected };
            foreach (PresetData p in settings.Presets)
            {
                PresetData pp = p;
                presets.DropDownItems.Add(new ToolStripMenuItem(p.Name, null, delegate { lamp.ApplyPreset(pp); }));
            }
            items.Add(presets);
            List<LightBarDevice> lamps = lamp.Lamps;
            if (lamps.Count > 1 || settings.Lamp != "")
            {
                ToolStripMenuItem which = new ToolStripMenuItem(L.T("Лампа", "Lamp")) { Enabled = !lamp.Inactive };
                which.DropDownItems.Add(new ToolStripMenuItem(string.Format(L.T("Все лампы ({0})", "All lamps ({0})"), lamps.Count), null, delegate { lamp.SetTarget(""); }) { Checked = settings.Lamp == "" });
                foreach (LightBarDevice d in lamps)
                {
                    string sn = d.Serial;
                    which.DropDownItems.Add(new ToolStripMenuItem("SN " + sn, null, delegate { lamp.SetTarget(sn); })
                        { Checked = string.Equals(settings.Lamp, sn, StringComparison.OrdinalIgnoreCase) });
                }
                items.Add(which);
            }
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem(L.T("Гасить при блокировке", "Turn off when locked"), null, delegate { chkOffLock.Checked = !chkOffLock.Checked; }) { Checked = settings.OffOnLock });
            items.Add(new ToolStripMenuItem(L.T("Гасить при сне", "Turn off during sleep"), null, delegate { chkOffSleep.Checked = !chkOffSleep.Checked; }) { Checked = settings.OffOnSleep });
            items.Add(new ToolStripMenuItem(L.T("Гасить при выключении ПК", "Turn off at PC shutdown"), null, delegate { chkOffShutdown.Checked = !chkOffShutdown.Checked; }) { Checked = settings.OffOnShutdown });
            return items.ToArray();
        }

        // ---------------- синхронизация с лампой ----------------
        /// <summary>Список ламп. Перестраивается, только когда изменился набор ламп или выбор:
        /// лампам при этом ничего не отправляется.</summary>
        void RebuildLampList()
        {
            List<LightBarDevice> lamps = lamp.Lamps;
            string key = settings.Lamp + "|" + string.Join(",", lamps.ConvertAll(delegate(LightBarDevice d) { return d.Serial; }).ToArray());
            cmbLamp.Enabled = !lamp.Inactive && (lamps.Count > 1 || settings.Lamp != "");
            if (key == lampListKey) return;
            lampListKey = key;

            updatingUi = true;
            try
            {
                cmbLamp.Items.Clear();
                lampChoices.Clear();
                cmbLamp.Items.Add(lamps.Count == 1 ? L.T("Все лампы (подключена одна)", "All lamps (one connected)") : string.Format(L.T("Все лампы сразу ({0})", "All lamps at once ({0})"), lamps.Count));
                lampChoices.Add("");
                foreach (LightBarDevice d in lamps)
                {
                    cmbLamp.Items.Add(string.Format("SN {0} — {1}", d.Serial, d.Info.ModelName));
                    lampChoices.Add(d.Serial);
                }
                if (settings.Lamp != "" && !lamp.HasLamp(settings.Lamp))
                {
                    cmbLamp.Items.Add(string.Format(L.T("SN {0} — не подключена", "SN {0} — not connected"), settings.Lamp));
                    lampChoices.Add(settings.Lamp);
                }
                int sel = lampChoices.FindIndex(delegate(string sn) { return string.Equals(sn, settings.Lamp, StringComparison.OrdinalIgnoreCase); });
                cmbLamp.SelectedIndex = sel < 0 ? 0 : sel;
            }
            finally { updatingUi = false; }
        }

        void OnLampSelected()
        {
            int i = cmbLamp.SelectedIndex;
            if (i < 0 || i >= lampChoices.Count) return;
            if (string.Equals(lampChoices[i], settings.Lamp, StringComparison.OrdinalIgnoreCase)) return;
            lamp.SetTarget(lampChoices[i]);   // Changed → RefreshFromLamp: ползунки покажут выбранную лампу
        }

        /// <summary>Прочитать лампу и показать её состояние.</summary>
        public void RefreshFromLamp()
        {
            RebuildLampList();
            lblStatus.Text = lamp.Status;
            bool ok = lamp.Connected;
            foreach (Control c in new Control[] { trkBright, trkKelvin, cmbEffect, btnColor, btnPower, cmbPreset })
                c.Enabled = ok;
            if (!ok) { SetLight(true, L.T("LightBar — лампа не найдена", "LightBar — lamp not found")); return; }

            LightState s = lamp.ReadState();
            if (s == null) { lblStatus.Text = lamp.Status; return; }

            updatingUi = true;
            try
            {
                int br, k;
                LightBarDevice.ChannelsToWhite(s.Cold, s.Warm, out br, out k);
                trkBright.Value = br;
                if (br > 0) trkKelvin.Value = Math.Max(trkKelvin.Minimum, Math.Min(trkKelvin.Maximum, (int)Math.Round(k / 50.0) * 50));
                int idx = Array.IndexOf(EffectOrder, s.Effect);
                if (s.Effect == RgbEffect.Static && s.R == 0 && s.G == 0 && s.B == 0) idx = 0;  // «тёмный» статичный = выкл
                cmbEffect.SelectedIndex = idx < 0 ? 0 : idx;
                if (s.R + s.G + s.B > 0) rgbColor = Color.FromArgb(s.R, s.G, s.B);
                pnlSwatch.BackColor = rgbColor;
                UpdateLabels();
            }
            finally { updatingUi = false; }

            bool dark = s.IsDark;
            btnPower.Text = PowerText(dark);
            SetLight(dark, dark ? L.T("LightBar — выключена", "LightBar — off") : string.Format("LightBar — {0} %, {1} K", trkBright.Value, trkKelvin.Value));
        }

        void SetLight(bool dark, string text)
        {
            IsDark = dark;
            if (text != null) TrayText = text.Length > 63 ? text.Substring(0, 63) : text;
            if (LightChanged != null) LightChanged(this, EventArgs.Empty);
        }

        void UpdateLabels()
        {
            lblBright.Text = trkBright.Value + " %";
            lblKelvin.Text = trkKelvin.Value + " K";
        }

        void OnWhiteSlider()
        {
            if (!updatingUi && trkKelvin.Value % 50 != 0)
            {
                // при перетаскивании TrackBar не держит шаг — выравниваем на 50 K
                int snapped = Math.Max(trkKelvin.Minimum, Math.Min(trkKelvin.Maximum, (int)Math.Round(trkKelvin.Value / 50.0) * 50));
                updatingUi = true; trkKelvin.Value = snapped; updatingUi = false;
            }
            UpdateLabels();
            if (updatingUi) return;
            // не чаще раза в 60 мс, всегда с последними значениями ползунков
            if (!whiteTimer.Enabled) whiteTimer.Start();
        }

        void SendWhite()
        {
            int br = trkBright.Value, k = trkKelvin.Value;
            lamp.Run(delegate(LightBarDevice d) { d.SetWhite(br, k); });
            RefreshPowerState();
        }

        void SendRgb()
        {
            if (cmbEffect.SelectedIndex < 0) return;
            RgbEffect fx = EffectOrder[cmbEffect.SelectedIndex];
            Color c = rgbColor;
            lamp.Run(delegate(LightBarDevice d) { d.SetRgb(fx, c.R, c.G, c.B); });
            RefreshPowerState();
        }

        void RefreshPowerState()
        {
            // считаем по ползункам, а не читаем лампу: полное чтение занимает ~50 мс и тормозит ползунки
            lblStatus.Text = lamp.Status;
            bool dark = trkBright.Value == 0 && cmbEffect.SelectedIndex <= 0;
            btnPower.Text = PowerText(dark);
            SetLight(dark, null);
        }

        static string PowerText(bool dark) { return dark ? L.T("Включить лампу", "Turn lamp on") : L.T("Выключить лампу", "Turn lamp off"); }

        void PickColor()
        {
            using (ColorDialog dlg = new ColorDialog { Color = rgbColor, FullOpen = true, AnyColor = true })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                rgbColor = dlg.Color;
                pnlSwatch.BackColor = rgbColor;
                if (cmbEffect.SelectedIndex <= 0 || EffectOrder[cmbEffect.SelectedIndex] == RgbEffect.Cycle || EffectOrder[cmbEffect.SelectedIndex] == RgbEffect.Rainbow)
                {
                    updatingUi = true; cmbEffect.SelectedIndex = 1; updatingUi = false;   // выбор цвета включает статичный эффект
                }
                SendRgb();
            }
        }

        // ---------------- пресеты ----------------
        void RebuildPresetList()
        {
            string sel = cmbPreset.SelectedItem as string;
            cmbPreset.Items.Clear();
            foreach (PresetData p in settings.Presets) cmbPreset.Items.Add(p.Name);
            int i = sel == null ? -1 : cmbPreset.Items.IndexOf(sel);
            cmbPreset.SelectedIndex = i >= 0 ? i : (cmbPreset.Items.Count > 0 ? 0 : -1);
        }

        PresetData SelectedPreset
        {
            get { return cmbPreset.SelectedIndex >= 0 ? settings.Presets[cmbPreset.SelectedIndex] : null; }
        }

        void ApplySelectedPreset()
        {
            PresetData p = SelectedPreset;
            if (p != null) lamp.ApplyPreset(p);
        }

        void SavePreset()
        {
            string name = Dialogs.Prompt(this, L.T("Название пресета:", "Preset name:"), SelectedPreset != null ? SelectedPreset.Name : L.T("Мой пресет", "My preset"));
            if (string.IsNullOrEmpty(name)) return;
            RgbEffect fx = EffectOrder[Math.Max(0, cmbEffect.SelectedIndex)];
            PresetData np = new PresetData(name, trkBright.Value, trkKelvin.Value, fx, rgbColor.R, rgbColor.G, rgbColor.B);
            int existing = settings.Presets.FindIndex(delegate(PresetData p) { return string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase); });
            if (existing >= 0) settings.Presets[existing] = np; else settings.Presets.Add(np);
            settings.Save();
            RebuildPresetList();
            cmbPreset.SelectedItem = name;
        }

        void DeletePreset()
        {
            PresetData p = SelectedPreset;
            if (p == null) return;
            if (MessageBox.Show(this, string.Format(L.T("Удалить пресет «{0}»?", "Delete preset \"{0}\"?"), p.Name), "LightBar", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            settings.Presets.Remove(p);
            settings.Save();
            RebuildPresetList();
        }

        // ---------------- настройки автоматики ----------------
        void OnSettingsUi()
        {
            settings.OffOnLock = chkOffLock.Checked;
            settings.OffOnSleep = chkOffSleep.Checked;
            settings.OffOnShutdown = chkOffShutdown.Checked;
            settings.FadeEnabled = chkFade.Checked;
            settings.FadeMs = (int)numFade.Value;
            numFade.Enabled = chkFade.Checked;
            settings.Save();
            lamp.OnSettingsChanged();
            if (SettingsChanged != null) SettingsChanged(this, EventArgs.Empty);
        }
    }
}
