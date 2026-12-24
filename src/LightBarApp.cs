// LightBar Control: окно + иконка в трее + автоматизация для ROG Aura Monitor Light Bar.
// C# 5, WinForms, AnyCPU. Настройки хранятся в settings.json рядом с exe.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace LightBar
{
    // ===================================================================== настройки
    public class PresetData
    {
        public string Name;
        public int Brightness;
        public int Kelvin;
        public string Effect;   // имя RgbEffect
        public int R, G, B;

        public PresetData() { }
        public PresetData(string name, int br, int k, RgbEffect fx, int r, int g, int b)
        {
            Name = name; Brightness = br; Kelvin = k; Effect = fx.ToString(); R = r; G = g; B = b;
        }

        public RgbEffect GetEffect()
        {
            RgbEffect fx;
            return Enum.TryParse(Effect, true, out fx) ? fx : RgbEffect.Off;
        }

        public LightState ToState()
        {
            LightState s = new LightState();
            LightBarDevice.WhiteToChannels(Brightness, Kelvin, out s.Cold, out s.Warm);
            s.Effect = GetEffect();
            s.R = (byte)R; s.G = (byte)G; s.B = (byte)B;
            return s;
        }
    }

    public class AppSettings
    {
        // Версия формата settings.json. Новое поле с умолчанием версии не требует: при загрузке
        // недостающие поля берут значение из инициализатора и сразу дописываются в файл.
        // Версию поднимают, когда существующие настройки надо преобразовать, и добавляют шаг в Migrate.
        public const int CurrentVersion = 1;

        public int SettingsVersion = CurrentVersion;
        public bool TrayEnabled = true;
        public bool StartWithWindows = false;
        public bool OffOnLock = true;
        public bool OffOnSleep = true;
        public bool FadeEnabled = true;   // плавное включение/выключение
        public int FadeMs = 350;
        public bool ApiEnabled = false;   // локальный HTTP API на 127.0.0.1
        public int ApiPort = 47370;
        public List<ApiKeyData> ApiKeys = new List<ApiKeyData>();
        public string Serial = "";
        public List<PresetData> Presets = new List<PresetData>();

        // не public — в JSON не попадают
        string filePath = DefaultPath;
        bool saveDisabled;

        public static string DefaultPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"); }
        }

        /// <summary>Загрузить settings.json рядом с exe; предупреждение (если есть) показать пользователю.</summary>
        public static AppSettings Load()
        {
            string warning;
            AppSettings s = Load(DefaultPath, out warning);
            if (warning != null) MessageBox.Show(warning, "LightBar", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return s;
        }

        /// <summary>
        /// Загрузка с проверкой версии и полей. Повреждённый файл не перезаписывается: он
        /// переименовывается в settings.json.broken-*, а программа стартует с умолчаниями.
        /// Перед миграцией делается копия settings.json.v{N}.bak.
        /// </summary>
        public static AppSettings Load(string path, out string warning)
        {
            warning = null;
            AppSettings s = null;
            Dictionary<string, object> raw = null;
            bool needSave = !File.Exists(path), blockSave = false;

            if (!needSave)
            {
                try
                {
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    raw = ser.DeserializeObject(text) as Dictionary<string, object>;
                    if (raw == null) throw new FormatException("в файле нет JSON-объекта");
                    s = ser.Deserialize<AppSettings>(text);
                }
                catch (Exception ex)
                {
                    s = null; raw = null;
                    string reason = ShortError(ex);
                    string bad = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    try
                    {
                        File.Move(path, bad);
                        needSave = true;
                        warning = string.Format("Файл настроек не читается: {0}\n\nОн сохранён как {1}, программа запущена с настройками по умолчанию. " +
                            "Пресеты и ключи API можно перенести из этой копии.", reason, Path.GetFileName(bad));
                    }
                    catch (Exception mv)
                    {
                        blockSave = true;   // не смогли отложить испорченный файл — не трогаем его вовсе
                        warning = string.Format("Файл настроек не читается: {0}\n\nОтложить его в сторону не удалось ({1}), поэтому изменения настроек " +
                            "в этом запуске сохраняться не будут.", reason, mv.Message);
                    }
                }
            }

            if (s == null) s = new AppSettings();
            s.filePath = path;

            if (raw != null)
            {
                int fileVersion = 0;
                object v;
                if (raw.TryGetValue("SettingsVersion", out v)) { try { fileVersion = Convert.ToInt32(v); } catch { } }

                if (fileVersion != CurrentVersion)
                {
                    string bak = path + ".v" + fileVersion + ".bak";
                    try { if (!File.Exists(bak)) File.Copy(path, bak); } catch { }
                    if (fileVersion > CurrentVersion)
                        warning = string.Format("Файл настроек записан более новой версией LightBar (формат {0}, эта программа знает {1}). " +
                            "Параметры, которых эта версия не знает, при сохранении пропадут. Копия файла: {2}.",
                            fileVersion, CurrentVersion, Path.GetFileName(bak));
                    else
                        s.Migrate(fileVersion, raw);
                    needSave = true;
                }

                // новые настройки, которых ещё нет в файле, дописываем со значениями по умолчанию
                foreach (FieldInfo f in typeof(AppSettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                    if (!raw.ContainsKey(f.Name)) needSave = true;
            }

            s.Normalize();
            s.SettingsVersion = CurrentVersion;
            s.saveDisabled = blockSave;
            if (needSave) s.Save();
            return s;
        }

        // JavaScriptSerializer кладёт в сообщение кусок файла после позиции ошибки — оставляем только суть
        static string ShortError(Exception ex)
        {
            string m = ex.Message ?? "";
            System.Text.RegularExpressions.Match pos = System.Text.RegularExpressions.Regex.Match(m, @"^(.*?)\s*\((\d+)\):");
            if (pos.Success) return pos.Groups[1].Value + " (символ " + pos.Groups[2].Value + ")";
            return m.Length > 200 ? m.Substring(0, 200) + "…" : m;
        }

        /// <summary>Пошаговое обновление настроек из старого формата. raw — файл как есть.</summary>
        void Migrate(int fromVersion, Dictionary<string, object> raw)
        {
            if (fromVersion < 1)
            {
                // 0 → 1: в файле появилось поле SettingsVersion. Остальное совместимо: недостающие
                // поля (плавность, API) уже получили значения по умолчанию.
            }
            // if (fromVersion < 2) { ... }
        }

        void Normalize()
        {
            if (Presets == null || Presets.Count == 0) Presets = DefaultPresets();
            Presets.RemoveAll(delegate(PresetData p) { return p == null || string.IsNullOrEmpty(p.Name); });
            if (Presets.Count == 0) Presets = DefaultPresets();
            if (ApiKeys == null) ApiKeys = new List<ApiKeyData>();
            ApiKeys.RemoveAll(delegate(ApiKeyData k) { return k == null || string.IsNullOrEmpty(k.Hash); });
            if (ApiPort < 1024 || ApiPort > 65535) ApiPort = 47370;
            FadeMs = Math.Max(50, Math.Min(3000, FadeMs));
            if (Serial == null) Serial = "";
        }

        /// <summary>Запись через временный файл: при сбое посреди записи старый settings.json остаётся целым.</summary>
        public void Save()
        {
            if (saveDisabled) return;
            string tmp = filePath + ".tmp";
            try
            {
                File.WriteAllText(tmp, PrettyJson(new JavaScriptSerializer().Serialize(this)), new UTF8Encoding(false));
                if (!File.Exists(filePath)) File.Move(tmp, filePath);
                else
                {
                    try { File.Replace(tmp, filePath, null); }
                    catch (IOException) { File.Copy(tmp, filePath, true); File.Delete(tmp); }
                }
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                MessageBox.Show("Не удалось сохранить настройки: " + ex.Message +
                    (ex is UnauthorizedAccessException ? "\n\nНет прав на запись в папку программы. Если программой пользуются несколько пользователей Windows, " +
                        "каждому нужна своя копия в своей папке." : ""), "LightBar");
            }
        }

        // Пресеты по умолчанию — значения из DisplayWidget Center.
        public static List<PresetData> DefaultPresets()
        {
            return new List<PresetData> {
                new PresetData("Чтение", 100, 5050, RgbEffect.Off, 0, 0, 0),
                new PresetData("Игра",    20, 5000, RgbEffect.Static, 255, 0, 0),
                new PresetData("Ночь",    10, 2700, RgbEffect.Off, 0, 0, 0),
                new PresetData("Кино",    30, 4000, RgbEffect.Off, 0, 0, 0),
                new PresetData("Музыка",  30, 4000, RgbEffect.Breath, 255, 0, 255),
            };
        }

        static string PrettyJson(string json)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            int indent = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '"' && (i == 0 || json[i - 1] != '\\')) inStr = !inStr;
                if (inStr) { sb.Append(ch); continue; }
                switch (ch)
                {
                    case '{': case '[': sb.Append(ch).Append("\r\n").Append(new string(' ', ++indent * 2)); break;
                    case '}': case ']': sb.Append("\r\n").Append(new string(' ', --indent * 2)).Append(ch); break;
                    case ',': sb.Append(ch).Append("\r\n").Append(new string(' ', indent * 2)); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }
    }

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
            catch (Exception ex) { MessageBox.Show("Не удалось изменить автозапуск: " + ex.Message, "LightBar"); }
        }
    }

    // ===================================================================== лампа + автоматизация
    public class LampController
    {
        readonly AppSettings settings;
        LightBarDevice dev;

        public event EventHandler Changed;   // статус, подключение или состояние лампы
        public string Status = "";

        // автоматическое выключение
        bool locked, suspended, autoOff;
        LightState autoSaved;
        // ручное выключение
        LightState manualSaved;

        readonly System.Windows.Forms.Timer reconnectTimer = new System.Windows.Forms.Timer();
        int restoreAttempts;

        // Сеанс не на консоли (компьютером пользуется другой пользователь Windows): лампу не трогаем,
        // при возвращении возвращаем своё состояние. См. SessionInfo.
        bool inactive;
        LightState inactiveSaved;
        readonly System.Windows.Forms.Timer sessionTimer = new System.Windows.Forms.Timer();
        // блокировку обрабатываем с задержкой: при смене пользователя за ней идёт отключение консоли,
        // и тогда гасить лампу не надо — она переходит другому пользователю
        readonly System.Windows.Forms.Timer lockTimer = new System.Windows.Forms.Timer();
        const string InactiveStatus = "Компьютером пользуется другой пользователь: лампу не трогаю";

        public LampController(AppSettings s)
        {
            settings = s;
            reconnectTimer.Interval = 2000;
            reconnectTimer.Tick += delegate { OnReconnectTick(); };
            sessionTimer.Interval = 1000;
            sessionTimer.Tick += delegate { CheckSession(); };
            sessionTimer.Start();
            lockTimer.Interval = 1500;
            lockTimer.Tick += delegate { lockTimer.Stop(); CheckSession(); Evaluate(); };
        }

        /// <summary>Сеанс этой копии не на консоли: лампой управляет копия другого пользователя.</summary>
        public bool Inactive { get { return inactive; } }

        /// <summary>Проверить, на консоли ли наш сеанс, и обработать переход. Зовётся раз в секунду
        /// и при событиях смены сеанса.</summary>
        public void CheckSession()
        {
            bool active = SessionInfo.IsActiveConsole;
            if (!active && !inactive)
            {
                // запомнить свой свет, пока лампа ещё наша; если она погашена блокировкой — свет до блокировки
                LightState mine = autoOff ? autoSaved : (dev != null ? ReadState() : null);
                inactive = true;
                inactiveSaved = mine;
                pendingRestore = null;
                lockTimer.Stop();
                reconnectTimer.Stop();
                DropDevice();
                Status = InactiveStatus;
                Raise();
            }
            else if (active && inactive)
            {
                inactive = false;
                LightState mine = inactiveSaved;
                inactiveSaved = null;
                if (ShouldBeOff)
                {
                    // вернулись на экран блокировки: погасить, а после разблокировки вернуть свой свет
                    if (!autoOff) { autoSaved = mine; autoOff = true; }
                    LightState cur = ReadState();
                    if (cur != null && !cur.IsDark) Run(delegate(LightBarDevice d) { d.FadeTo(cur, Dark(), Fade); });
                    Status = "Лампа погашена автоматически (блокировка)";
                }
                else
                {
                    autoOff = false;
                    autoSaved = null;
                    if (mine != null) { pendingRestore = mine; restoreAttempts = 0; TryRestore(); }
                    else Connect();
                }
                Raise();
            }
        }

        int Fade { get { return settings.FadeEnabled ? Math.Max(0, Math.Min(3000, settings.FadeMs)) : 0; } }

        static LightState Dark() { return new LightState { Effect = RgbEffect.Off }; }

        public bool Connected { get { return dev != null; } }
        public LightBarDevice Device { get { return dev; } }
        public bool IsAutoOff { get { return autoOff; } }

        void Raise() { if (Changed != null) Changed(this, EventArgs.Empty); }

        /// <summary>Закрыть текущее подключение (дескриптор HID), например после ошибки.</summary>
        void DropDevice()
        {
            if (dev == null) return;
            try { dev.Dispose(); } catch { }
            dev = null;
        }

        public bool Connect()
        {
            DropDevice();
            if (inactive) { Status = InactiveStatus; Raise(); return false; }
            try
            {
                dev = LightBarDevice.Find(settings.Serial);
                if (dev == null && !string.IsNullOrEmpty(settings.Serial)) dev = LightBarDevice.Find(null);
            }
            catch (Exception ex) { dev = null; Status = "Ошибка поиска лампы: " + ex.Message; }
            if (dev != null)
            {
                Status = string.Format("{0} ({1}), SN {2}, прошивка {3}", dev.Info.ProductName, dev.Info.ModelName, dev.Serial, dev.Info.FirmwareVersion);
                if (settings.Serial != dev.Serial) { settings.Serial = dev.Serial; settings.Save(); }
            }
            else if (Status == "" || !Status.StartsWith("Ошибка")) Status = "Лампа не найдена, ищу…";
            if (dev == null) reconnectTimer.Start();
            Raise();
            return dev != null;
        }

        /// <summary>Выполнить действие с лампой; при ошибке — переподключиться и повторить один раз.</summary>
        public bool Run(Action<LightBarDevice> action)
        {
            if (inactive) { Status = InactiveStatus; return false; }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (dev == null && !Connect()) return false;
                try { action(dev); return true; }
                catch (Exception ex)
                {
                    Status = "Ошибка: " + ex.Message;
                    DropDevice();
                }
            }
            reconnectTimer.Start();
            Raise();
            return false;
        }

        public LightState ReadState()
        {
            LightState s = null;
            Run(delegate(LightBarDevice d) { s = d.GetState(); });
            return s;
        }

        void OnReconnectTick()
        {
            if (inactive) { reconnectTimer.Stop(); return; }
            if (dev == null && !Connect()) return;
            // подключились: если ждём восстановления после сна — пробуем
            if (pendingRestore != null) TryRestore();
            if (dev != null && pendingRestore == null) reconnectTimer.Stop();
        }

        // ---------- ручное вкл/выкл ----------
        public bool IsLampDark()
        {
            LightState s = ReadState();
            return s != null && s.IsDark;
        }

        public int DefaultFade { get { return Fade; } }
        public AppSettings Settings { get { return settings; } }
        public void Notify() { Raise(); }

        public void TogglePower()
        {
            LightState cur = ReadState();
            if (cur == null) return;
            if (cur.IsDark) TurnOn(cur, Fade); else TurnOff(cur, Fade);
        }

        public bool TurnOn(int fadeMs)
        {
            LightState cur = ReadState();
            return cur != null && TurnOn(cur, fadeMs);
        }

        public bool TurnOff(int fadeMs)
        {
            LightState cur = ReadState();
            return cur != null && TurnOff(cur, fadeMs);
        }

        bool TurnOn(LightState cur, int fadeMs)
        {
            if (!cur.IsDark) return true;
            LightState target = manualSaved;
            if (target == null || target.IsDark)
            {
                PresetData p = settings.Presets.Count > 0 ? settings.Presets[0] : new PresetData("", 60, 5000, RgbEffect.Off, 0, 0, 0);
                target = p.ToState();
            }
            bool ok = Run(delegate(LightBarDevice d) { d.FadeTo(cur, target, fadeMs); });
            if (ok) manualSaved = null;
            Raise();
            return ok;
        }

        bool TurnOff(LightState cur, int fadeMs)
        {
            if (!cur.IsDark) manualSaved = cur;
            bool ok = Run(delegate(LightBarDevice d) { d.FadeTo(cur, Dark(), fadeMs); });
            Raise();
            return ok;
        }

        public bool ApplyState(LightState target, int fadeMs)
        {
            bool ok = Run(delegate(LightBarDevice d) { d.FadeTo(target, fadeMs); });
            if (ok) manualSaved = null;
            Raise();
            return ok;
        }

        public void ApplyPreset(PresetData p)
        {
            ApplyState(p.ToState(), Fade);
        }

        // ---------- автоматизация: блокировка и сон ----------
        public void OnSessionLock() { locked = true; lockTimer.Stop(); lockTimer.Start(); }
        public void OnSessionUnlock() { locked = false; lockTimer.Stop(); CheckSession(); Evaluate(); }
        public void OnSuspend() { suspended = true; Evaluate(); }
        public void OnResume() { suspended = false; Evaluate(); }
        public void OnSettingsChanged() { Evaluate(); }

        bool ShouldBeOff
        {
            get { return (locked && settings.OffOnLock) || (suspended && settings.OffOnSleep); }
        }

        LightState pendingRestore;

        void Evaluate()
        {
            if (inactive) return;   // не наш компьютер сейчас; при возвращении CheckSession всё пересчитает
            if (ShouldBeOff && !autoOff)
            {
                LightState cur = ReadState();
                autoSaved = cur;
                autoOff = true;
                pendingRestore = null;
                Run(delegate(LightBarDevice d) { d.FadeTo(cur, Dark(), Fade); });
                Status = "Лампа погашена автоматически (" + (suspended ? "сон" : "блокировка") + ")";
                Raise();
            }
            else if (!ShouldBeOff && autoOff)
            {
                autoOff = false;
                pendingRestore = autoSaved;
                autoSaved = null;
                restoreAttempts = 0;
                TryRestore();
            }
        }

        void TryRestore()
        {
            if (pendingRestore == null) return;
            LightState s = pendingRestore;
            // после сна USB может появиться не сразу — пробуем до ~30 секунд; старый дескриптор после сна недействителен
            DropDevice();
            if (Run(delegate(LightBarDevice d) { d.FadeTo(s, Fade); }))
            {
                pendingRestore = null;
                Raise();   // Run уже подключился заново: статус и окно обновятся
            }
            else if (++restoreAttempts < 15) reconnectTimer.Start();
            else { pendingRestore = null; Status = "Не удалось восстановить свет после сна/блокировки"; }
            Raise();
        }
    }

    // ===================================================================== иконка
    static class AppIcon
    {
        public static Icon Create(bool on)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                if (on)
                {
                    using (LinearGradientBrush glow = new LinearGradientBrush(new Rectangle(4, 10, 24, 20), Color.FromArgb(220, 255, 214, 140), Color.FromArgb(0, 255, 214, 140), 90f))
                        g.FillPolygon(glow, new[] { new Point(7, 11), new Point(25, 11), new Point(31, 30), new Point(1, 30) });
                }
                using (GraphicsPath p = RoundRect(new Rectangle(2, 3, 28, 8), 4))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 40, 40, 44)))
                    g.FillPath(b, p);
                using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(255, 255, 230, 180) : Color.FromArgb(255, 110, 110, 110)))
                    g.FillRectangle(b, 5, 9, 22, 2);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, rad * 2, rad * 2, 180, 90);
            p.AddArc(r.Right - rad * 2, r.Y, rad * 2, rad * 2, 270, 90);
            p.AddArc(r.Right - rad * 2, r.Bottom - rad * 2, rad * 2, rad * 2, 0, 90);
            p.AddArc(r.X, r.Bottom - rad * 2, rad * 2, rad * 2, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ===================================================================== главное окно
    public class MainForm : Form
    {
        readonly AppSettings settings;
        readonly LampController lamp;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        readonly Icon iconOn = AppIcon.Create(true), iconOff = AppIcon.Create(false);

        TrackBar trkBright, trkKelvin;
        Label lblBright, lblKelvin, lblStatus;
        ComboBox cmbEffect, cmbPreset;
        Button btnColor, btnPower;
        Panel pnlSwatch;
        CheckBox chkTray, chkAutostart, chkOffLock, chkOffSleep, chkFade, chkApi;
        NumericUpDown numFade, numPort;
        Label lblApi;
        readonly ApiServer api;

        Color rgbColor = Color.Red;
        bool updatingUi, exiting;
        readonly System.Windows.Forms.Timer whiteTimer = new System.Windows.Forms.Timer();
        readonly bool startHidden;

        static readonly RgbEffect[] EffectOrder = { RgbEffect.Off, RgbEffect.Static, RgbEffect.Breath, RgbEffect.Strobe, RgbEffect.Cycle, RgbEffect.Rainbow };
        static readonly string[] EffectNames = { "Выкл", "Статичный цвет", "Дыхание", "Стробоскоп", "Цикл цветов", "Радуга" };

        public MainForm(AppSettings s, bool startInTray)
        {
            settings = s;
            lamp = new LampController(s);
            lamp.Changed += delegate { if (IsHandleCreated) BeginInvoke((MethodInvoker)RefreshFromLamp); };
            // API слушает только копия того, кто за компьютером: порт один на всех пользователей Windows.
            // Раз в 5 секунд — повторная попытка, если порт ещё держит копия, которая только что ушла в фон.
            apiTimer.Interval = 5000;
            apiTimer.Tick += delegate { if (lamp.Inactive != apiInactive || (!lamp.Inactive && settings.ApiEnabled && !api.Running)) UpdateApi(); };
            apiTimer.Start();
            startHidden = startInTray;
            api = new ApiServer(new ApiHandler(lamp, this).Handle);

            Text = "LightBar — ROG Aura Monitor Light Bar";
            Icon = iconOn;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(440, 500);
            StartPosition = FormStartPosition.CenterScreen;

            BuildUi();
            BuildTray();

            whiteTimer.Interval = 60;
            whiteTimer.Tick += delegate { whiteTimer.Stop(); SendWhite(); };

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        // ---------------- построение интерфейса ----------------
        void BuildUi()
        {
            int y = 10;
            GroupBox gWhite = Group("Белый свет", ref y, 112);
            trkBright = Track(gWhite, 22, 0, 100, 10, 1, 10);
            lblBright = Value(gWhite, 22);
            Caption(gWhite, "Яркость", 22);
            trkKelvin = Track(gWhite, 64, LightBarDevice.MinKelvin, LightBarDevice.MaxKelvin, 500, 50, 500);
            lblKelvin = Value(gWhite, 64);
            Caption(gWhite, "Температура", 64);
            trkBright.ValueChanged += delegate { OnWhiteSlider(); };
            trkKelvin.ValueChanged += delegate { OnWhiteSlider(); };

            GroupBox gRgb = Group("RGB-подсветка", ref y, 64);
            Caption(gRgb, "Эффект", 24);
            cmbEffect = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 100, Top = 24, Width = 170 };
            cmbEffect.Items.AddRange(EffectNames);
            cmbEffect.SelectedIndexChanged += delegate { if (!updatingUi) SendRgb(); };
            gRgb.Controls.Add(cmbEffect);
            pnlSwatch = new Panel { Left = 282, Top = 25, Width = 22, Height = 22, BorderStyle = BorderStyle.FixedSingle, BackColor = rgbColor };
            gRgb.Controls.Add(pnlSwatch);
            btnColor = new Button { Text = "Цвет…", Left = 312, Top = 23, Width = 100 };
            btnColor.Click += delegate { PickColor(); };
            gRgb.Controls.Add(btnColor);

            GroupBox gPreset = Group("Пресеты", ref y, 64);
            cmbPreset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 12, Top = 24, Width = 150 };
            gPreset.Controls.Add(cmbPreset);
            Button btnApply = SmallButton(gPreset, "Применить", 170, 24);
            btnApply.Click += delegate { ApplySelectedPreset(); };
            Button btnSave = SmallButton(gPreset, "Сохранить…", 252, 24);
            btnSave.Click += delegate { SavePreset(); };
            Button btnDel = SmallButton(gPreset, "Удалить", 334, 24);
            btnDel.Click += delegate { DeletePreset(); };
            cmbPreset.DoubleClick += delegate { ApplySelectedPreset(); };

            GroupBox gSet = Group("Настройки", ref y, 142);
            chkTray = Check(gSet, "Иконка в трее (крестик сворачивает в трей)", 22, settings.TrayEnabled);
            chkAutostart = Check(gSet, "Запускать вместе с Windows", 44, settings.StartWithWindows);
            chkOffLock = Check(gSet, "Гасить лампу при блокировке ПК", 66, settings.OffOnLock);
            chkOffSleep = Check(gSet, "Гасить лампу при сне ПК", 88, settings.OffOnSleep);
            chkFade = Check(gSet, "Плавное включение и выключение, мс:", 110, settings.FadeEnabled);
            chkFade.Width = 250;
            numFade = new NumericUpDown { Left = 266, Top = 110, Width = 70, Minimum = 50, Maximum = 3000, Increment = 50,
                                          Value = Math.Max(50, Math.Min(3000, settings.FadeMs)), Enabled = settings.FadeEnabled };
            gSet.Controls.Add(numFade);
            EventHandler onSet = delegate { OnSettingsUi(); };
            chkTray.CheckedChanged += onSet; chkAutostart.CheckedChanged += onSet;
            chkOffLock.CheckedChanged += onSet; chkOffSleep.CheckedChanged += onSet;
            chkFade.CheckedChanged += onSet; numFade.ValueChanged += onSet;

            GroupBox gApi = Group("API", ref y, 78);
            chkApi = Check(gApi, "Локальный API: http://127.0.0.1:", 22, settings.ApiEnabled);
            chkApi.Width = 200;
            numPort = new NumericUpDown { Left = 214, Top = 22, Width = 70, Minimum = 1024, Maximum = 65535, Value = settings.ApiPort };
            gApi.Controls.Add(numPort);
            Button btnKeys = new Button { Text = "Ключи…", Left = 312, Top = 21, Width = 100 };
            btnKeys.Click += delegate { using (KeysForm f = new KeysForm(settings, delegate { UpdateApi(); })) f.ShowDialog(this); };
            gApi.Controls.Add(btnKeys);
            lblApi = new Label { Left = 12, Top = 52, Width = 400, ForeColor = SystemColors.GrayText };
            gApi.Controls.Add(lblApi);
            chkApi.CheckedChanged += onSet;
            numPort.ValueChanged += onSet;

            btnPower = new Button { Text = "Выключить лампу", Left = 10, Top = y + 4, Width = 160, Height = 30 };
            btnPower.Click += delegate { lamp.TogglePower(); };
            Controls.Add(btnPower);
            Button btnRefresh = new Button { Text = "Обновить", Left = 180, Top = y + 4, Width = 90, Height = 30 };
            btnRefresh.Click += delegate { if (!lamp.Connected) lamp.Connect(); else RefreshFromLamp(); };
            Controls.Add(btnRefresh);
            lblStatus = new Label { Left = 10, Top = y + 42, Width = 420, Height = 36, ForeColor = SystemColors.GrayText };
            Controls.Add(lblStatus);
            ClientSize = new Size(440, y + 82);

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
        static CheckBox Check(Control parent, string text, int top, bool value)
        {
            CheckBox c = new CheckBox { Text = text, Left = 12, Top = top, Width = 396, Checked = value };
            parent.Controls.Add(c);
            return c;
        }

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
            ToolStripMenuItem open = new ToolStripMenuItem("Открыть", null, delegate { ShowMain(); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            trayMenu.Items.Add(open);
            trayMenu.Items.Add(new ToolStripSeparator());
            bool dark = lamp.Connected && lamp.IsLampDark();
            trayMenu.Items.Add(new ToolStripMenuItem(dark ? "Включить лампу" : "Выключить лампу", null, delegate { lamp.TogglePower(); }) { Enabled = lamp.Connected });
            ToolStripMenuItem presets = new ToolStripMenuItem("Пресеты") { Enabled = lamp.Connected };
            foreach (PresetData p in settings.Presets)
            {
                PresetData pp = p;
                presets.DropDownItems.Add(new ToolStripMenuItem(p.Name, null, delegate { lamp.ApplyPreset(pp); }));
            }
            trayMenu.Items.Add(presets);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem("Гасить при блокировке", null, delegate { chkOffLock.Checked = !chkOffLock.Checked; }) { Checked = settings.OffOnLock });
            trayMenu.Items.Add(new ToolStripMenuItem("Гасить при сне", null, delegate { chkOffSleep.Checked = !chkOffSleep.Checked; }) { Checked = settings.OffOnSleep });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem("Выход", null, delegate { ExitApp(); }));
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
                UpdateApi();
                if (startHidden && !settings.TrayEnabled) WindowState = FormWindowState.Minimized;
            });
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (lamp.Connected) RefreshFromLamp();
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
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            api.Stop();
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

        void ExitApp()
        {
            exiting = true;
            Close();
        }

        // ---------------- системные события ----------------
        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) BeginInvoke((MethodInvoker)lamp.OnSessionLock);
            else if (e.Reason == SessionSwitchReason.SessionUnlock) BeginInvoke((MethodInvoker)lamp.OnSessionUnlock);
            else BeginInvoke((MethodInvoker)lamp.CheckSession);   // смена пользователя, удалённый вход
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            // Suspend выполняем синхронно: после возврата из обработчика система может уснуть
            if (e.Mode == PowerModes.Suspend) Invoke((MethodInvoker)lamp.OnSuspend);
            else if (e.Mode == PowerModes.Resume) BeginInvoke((MethodInvoker)lamp.OnResume);
        }

        // ---------------- синхронизация с лампой ----------------
        void RefreshFromLamp()
        {
            lblStatus.Text = lamp.Status;
            bool ok = lamp.Connected;
            foreach (Control c in new Control[] { trkBright, trkKelvin, cmbEffect, btnColor, btnPower, cmbPreset })
                c.Enabled = ok;
            if (!ok) { tray.Icon = iconOff; tray.Text = "LightBar — лампа не найдена"; return; }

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
            btnPower.Text = dark ? "Включить лампу" : "Выключить лампу";
            tray.Icon = dark ? iconOff : iconOn;
            string t = dark ? "LightBar — выключена" : string.Format("LightBar — {0} %, {1} K", trkBright.Value, trkKelvin.Value);
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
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
            btnPower.Text = dark ? "Включить лампу" : "Выключить лампу";
            tray.Icon = dark ? iconOff : iconOn;
        }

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
            string name = Prompt("Название пресета:", SelectedPreset != null ? SelectedPreset.Name : "Мой пресет");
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
            if (MessageBox.Show(this, "Удалить пресет «" + p.Name + "»?", "LightBar", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            settings.Presets.Remove(p);
            settings.Save();
            RebuildPresetList();
        }

        string Prompt(string text, string value) { return Dialogs.Prompt(this, text, value); }

        // ---------------- настройки ----------------
        void OnSettingsUi()
        {
            bool autostartChanged = settings.StartWithWindows != chkAutostart.Checked;
            settings.TrayEnabled = chkTray.Checked;
            settings.StartWithWindows = chkAutostart.Checked;
            settings.OffOnLock = chkOffLock.Checked;
            settings.OffOnSleep = chkOffSleep.Checked;
            settings.FadeEnabled = chkFade.Checked;
            settings.FadeMs = (int)numFade.Value;
            numFade.Enabled = chkFade.Checked;
            settings.ApiEnabled = chkApi.Checked;
            settings.ApiPort = (int)numPort.Value;
            settings.Save();
            tray.Visible = settings.TrayEnabled;
            if (autostartChanged) Autostart.Apply(settings.StartWithWindows);
            lamp.OnSettingsChanged();
            UpdateApi();
        }

        readonly System.Windows.Forms.Timer apiTimer = new System.Windows.Forms.Timer();
        bool apiInactive;

        void UpdateApi()
        {
            api.SetKeys(settings.ApiKeys);
            apiInactive = lamp.Inactive;
            if (!settings.ApiEnabled)
            {
                api.Stop();
                lblApi.Text = "API выключен";
            }
            else if (lamp.Inactive)
            {
                api.Stop();
                lblApi.Text = "API остановлен: за компьютером другой пользователь, порт отдан его копии";
            }
            else
            {
                if (!api.Running || api.Port != settings.ApiPort) api.Start(settings.ApiPort);
                if (!api.Running) lblApi.Text = "Не удалось запустить API: " + api.LastError;
                else if (settings.ApiKeys.Count == 0) lblApi.Text = "API работает, но ключей нет: все запросы отклоняются";
                else lblApi.Text = string.Format("Работает: http://127.0.0.1:{0}/api · ключей: {1}", api.Port, settings.ApiKeys.Count);
            }
            numPort.Enabled = true;
        }
    }

    // ===================================================================== точка входа
    static class Program
    {
        const string MutexName = @"Local\LightBarControl.SingleInstance";
        const string ShowEventName = @"Local\LightBarControl.Show";

        [STAThread]
        static void Main(string[] args)
        {
            bool startInTray = false;
            foreach (string a in args)
                if (a.Equals("/tray", StringComparison.OrdinalIgnoreCase) || a.Equals("--tray", StringComparison.OrdinalIgnoreCase)) startInTray = true;

            bool created;
            using (Mutex mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    // уже запущено — показать существующее окно
                    try { using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set(); } catch { }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                AppSettings settings = AppSettings.Load();
                MainForm form = new MainForm(settings, startInTray);

                using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                {
                    Thread listener = new Thread(delegate()
                    {
                        while (showEvent.WaitOne())
                        {
                            try { form.BeginInvoke((MethodInvoker)form.ShowMain); } catch { return; }
                        }
                    });
                    listener.IsBackground = true;
                    listener.Start();
                    Application.Run(form);
                }
            }
        }
    }
}
