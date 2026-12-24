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

    /// <summary>Свет лампы, погашенной при завершении работы Windows: его возвращают при следующем запуске.</summary>
    public class SavedLight
    {
        public string Serial;
        public int Cold, Warm;
        public string Effect;   // имя RgbEffect
        public int R, G, B;

        public SavedLight() { }
        public SavedLight(string serial, LightState s)
        {
            Serial = serial; Cold = s.Cold; Warm = s.Warm; Effect = s.Effect.ToString(); R = s.R; G = s.G; B = s.B;
        }

        static byte ToByte(int v) { return (byte)Math.Max(0, Math.Min(255, v)); }

        /// <summary>Состояние для лампы. Значения из файла ограничиваются: каналы 0–255, сумма белых
        /// не больше предела мощности (при превышении оба канала уменьшаются в одной пропорции).</summary>
        public LightState ToState()
        {
            RgbEffect fx;
            if (!Enum.TryParse(Effect, true, out fx)) fx = RgbEffect.Off;
            int c = Math.Max(0, Cold), w = Math.Max(0, Warm);
            if (c + w > LightBarDevice.MaxWhiteSum)
            {
                int sum = c + w;
                c = c * LightBarDevice.MaxWhiteSum / sum;
                w = w * LightBarDevice.MaxWhiteSum / sum;
            }
            return new LightState { Cold = ToByte(c), Warm = ToByte(w), Effect = fx, R = ToByte(R), G = ToByte(G), B = ToByte(B) };
        }
    }

    public class AppSettings
    {
        // Версия формата settings.json. Новое поле с умолчанием версии не требует: при загрузке
        // недостающие поля берут значение из инициализатора и сразу дописываются в файл.
        // Версию поднимают, когда существующие настройки надо преобразовать, и добавляют шаг в Migrate.
        public const int CurrentVersion = 2;

        public int SettingsVersion = CurrentVersion;
        public string Language = L.Auto;    // auto — как в Windows, ru, en
        public bool TrayEnabled = true;
        public bool StartWithWindows = true;
        public bool OffOnLock = true;
        public bool OffOnSleep = true;
        public bool OffOnShutdown = true;   // гасить при завершении работы и перезагрузке Windows
        public bool FadeEnabled = true;   // плавное включение/выключение
        public int FadeMs = 350;
        public bool ApiEnabled = false;   // локальный HTTP API на 127.0.0.1
        public int ApiPort = 47370;
        public List<ApiKeyData> ApiKeys = new List<ApiKeyData>();
        // какими лампами управлять: "" — всеми подключёнными сразу, иначе серийный номер одной лампы
        public string Lamp = "";
        public List<PresetData> Presets = new List<PresetData>();
        // свет ламп, погашенных при последнем завершении работы; пусто — возвращать нечего
        public List<SavedLight> ShutdownSaved = new List<SavedLight>();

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
                    if (raw == null) throw new FormatException(L.T("в файле нет JSON-объекта", "the file has no JSON object"));
                    s = ser.Deserialize<AppSettings>(text);
                    L.Set(s.Language);   // предупреждения ниже — уже на языке из настроек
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
                        warning = string.Format(L.T("Файл настроек не читается: {0}\n\nОн сохранён как {1}, программа запущена с настройками по умолчанию. " +
                            "Пресеты и ключи API можно перенести из этой копии.",
                            "The settings file cannot be read: {0}\n\nIt was saved as {1}, and the program started with default settings. " +
                            "Presets and API keys can be copied over from that file."), reason, Path.GetFileName(bad));
                    }
                    catch (Exception mv)
                    {
                        blockSave = true;   // не смогли отложить испорченный файл — не трогаем его вовсе
                        warning = string.Format(L.T("Файл настроек не читается: {0}\n\nОтложить его в сторону не удалось ({1}), поэтому изменения настроек " +
                            "в этом запуске сохраняться не будут.",
                            "The settings file cannot be read: {0}\n\nIt could not be moved aside ({1}), so settings changes " +
                            "will not be saved during this run."), reason, mv.Message);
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
                        warning = string.Format(L.T("Файл настроек записан более новой версией LightBar (формат {0}, эта программа знает {1}). " +
                            "Параметры, которых эта версия не знает, при сохранении пропадут. Копия файла: {2}.",
                            "The settings file was written by a newer LightBar (format {0}, this version knows {1}). " +
                            "Settings this version does not know will be lost when it saves. Backup copy: {2}."),
                            fileVersion, CurrentVersion, Path.GetFileName(bak));
                    else
                        s.Migrate(fileVersion, raw);
                    needSave = true;
                }

                // новые настройки, которых ещё нет в файле, дописываем со значениями по умолчанию
                foreach (FieldInfo f in typeof(AppSettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                    if (!raw.ContainsKey(f.Name)) needSave = true;
            }

            s.Language = L.Normalize(s.Language);
            L.Set(s.Language);   // до Normalize: пресеты по умолчанию получают названия на этом языке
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
            if (pos.Success) return pos.Groups[1].Value + L.T(" (символ ", " (character ") + pos.Groups[2].Value + ")";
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
            if (fromVersion < 2)
            {
                // 1 → 2: вместо Serial (последняя найденная лампа, заполнялся сам) — Lamp, выбор
                // пользователя. Ламп может быть несколько; по умолчанию команды идут всем.
                Lamp = "";
            }
            // if (fromVersion < 3) { ... }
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
            Lamp = (Lamp ?? "").Trim();
            if (ShutdownSaved == null) ShutdownSaved = new List<SavedLight>();
            ShutdownSaved.RemoveAll(delegate(SavedLight l) { return l == null || string.IsNullOrEmpty(l.Serial); });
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
                MessageBox.Show(L.T("Не удалось сохранить настройки: ", "Could not save settings: ") + ex.Message +
                    (ex is UnauthorizedAccessException ? L.T("\n\nНет прав на запись в папку программы. Если программой пользуются несколько пользователей Windows, " +
                        "каждому нужна своя копия в своей папке.",
                        "\n\nNo permission to write to the program folder. If several Windows users run the program, " +
                        "each needs their own copy in their own folder.") : ""), "LightBar");
            }
        }

        // Пресеты по умолчанию — значения из DisplayWidget Center. Названия — на языке интерфейса в момент создания.
        public static List<PresetData> DefaultPresets()
        {
            return new List<PresetData> {
                new PresetData(L.T("Чтение", "Reading"), 100, 5050, RgbEffect.Off, 0, 0, 0),
                new PresetData(L.T("Игра", "Game"),    20, 5000, RgbEffect.Static, 255, 0, 0),
                new PresetData(L.T("Ночь", "Night"),    10, 2700, RgbEffect.Off, 0, 0, 0),
                new PresetData(L.T("Кино", "Movie"),    30, 4000, RgbEffect.Off, 0, 0, 0),
                new PresetData(L.T("Музыка", "Music"),  30, 4000, RgbEffect.Breath, 255, 0, 255),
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
            catch (Exception ex) { MessageBox.Show(L.T("Не удалось изменить автозапуск: ", "Could not change autostart: ") + ex.Message, "LightBar"); }
        }
    }

    // ===================================================================== лампы + автоматизация
    // Ламп может быть несколько. Программа держит открытыми все подключённые лампы. Команды окна,
    // трея и API идут целевым лампам: всем сразу (settings.Lamp пусто) или одной, по серийному
    // номеру. Автоматика блокировки и сна гасит и возвращает все лампы, каждой — её собственный свет.
    // Окно и API показывают состояние главной лампы — первой из целевых (лампы упорядочены по SN).
    public class LampController
    {
        readonly AppSettings settings;
        readonly List<LightBarDevice> devs = new List<LightBarDevice>();
        // пути HID на момент последнего опроса: по их изменению видно, что лампу подключили или отключили
        List<string> seenPaths = new List<string>();

        public event EventHandler Changed;   // статус, подключение или состояние лампы
        // Строка состояния — функция, а не готовый текст: её перечитывают при каждом показе,
        // поэтому после смены языка она сразу на новом языке.
        Func<string> statusText = delegate { return ""; };
        bool statusError;   // в строке ошибка: «лампа не найдена» её не затирает
        public string Status { get { return statusText(); } }
        void SetStatus(Func<string> text, bool error) { statusText = text; statusError = error; }
        void SetStatus(Func<string> text) { SetStatus(text, false); }
        static string InactiveStatus() { return L.T("Компьютером пользуется другой пользователь: лампу не трогаю", "Another user is using the PC: leaving the lamp alone"); }

        // автоматическое выключение; свет каждой лампы хранится по её серийному номеру
        bool locked, suspended, autoOff;
        Dictionary<string, LightState> autoSaved = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, LightState> pendingRestore = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
        // ручное выключение
        readonly Dictionary<string, LightState> manualSaved = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);

        readonly System.Windows.Forms.Timer reconnectTimer = new System.Windows.Forms.Timer();
        int restoreAttempts;

        // Сеанс не на консоли (компьютером пользуется другой пользователь Windows): лампы не трогаем,
        // при возвращении возвращаем своё состояние. См. SessionInfo.
        bool inactive;
        Dictionary<string, LightState> inactiveSaved = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
        readonly System.Windows.Forms.Timer sessionTimer = new System.Windows.Forms.Timer();
        int sessionTicks;
        // блокировку обрабатываем с задержкой: при смене пользователя за ней идёт отключение консоли,
        // и тогда гасить лампы не надо — они переходят другому пользователю
        readonly System.Windows.Forms.Timer lockTimer = new System.Windows.Forms.Timer();

        // на время одного запроса API: "" — все лампы, иначе серийный номер; null — как в настройках
        string lampOverride;

        public LampController(AppSettings s)
        {
            settings = s;
            reconnectTimer.Interval = 2000;
            reconnectTimer.Tick += delegate { OnReconnectTick(); };
            sessionTimer.Interval = 1000;
            sessionTimer.Tick += delegate { CheckSession(); if (++sessionTicks % 3 == 0) ScanForChanges(); };
            sessionTimer.Start();
            lockTimer.Interval = 1500;
            lockTimer.Tick += delegate { lockTimer.Stop(); CheckSession(); Evaluate(); };
        }

        int Fade { get { return settings.FadeEnabled ? Math.Max(0, Math.Min(3000, settings.FadeMs)) : 0; } }

        static LightState Dark() { return new LightState { Effect = RgbEffect.Off }; }

        // ---------- какие лампы ----------
        /// <summary>Есть хотя бы одна целевая лампа.</summary>
        public bool Connected { get { return Targets().Count > 0; } }
        /// <summary>Главная лампа: первая из целевых; null — нет ни одной.</summary>
        public LightBarDevice Device { get { List<LightBarDevice> t = Targets(); return t.Count > 0 ? t[0] : null; } }
        /// <summary>Все подключённые лампы по порядку серийных номеров.</summary>
        public List<LightBarDevice> Lamps { get { return new List<LightBarDevice>(devs); } }
        /// <summary>Сеанс этой копии не на консоли: лампами управляет копия другого пользователя.</summary>
        public bool Inactive { get { return inactive; } }
        public bool IsAutoOff { get { return autoOff; } }

        /// <summary>Какими лампами управлять сейчас: "" — всеми, иначе серийный номер.</summary>
        public string TargetSerial { get { return lampOverride ?? settings.Lamp ?? ""; } }

        List<LightBarDevice> Targets()
        {
            string sn = TargetSerial;
            if (sn == "") return new List<LightBarDevice>(devs);
            return devs.FindAll(delegate(LightBarDevice d) { return string.Equals(d.Serial, sn, StringComparison.OrdinalIgnoreCase); });
        }

        LightBarDevice BySerial(string sn)
        {
            return devs.Find(delegate(LightBarDevice d) { return string.Equals(d.Serial, sn, StringComparison.OrdinalIgnoreCase); });
        }

        /// <summary>Подключена ли лампа с таким серийным номером.</summary>
        public bool HasLamp(string serial) { return BySerial(serial) != null; }

        /// <summary>Выбрать, какими лампами управлять: "" — всеми, иначе серийный номер. Сохраняется в настройках.</summary>
        public void SetTarget(string serial)
        {
            settings.Lamp = serial ?? "";
            settings.Save();
            UpdateStatus();
            Raise();
        }

        /// <summary>Выполнить f для других целевых ламп (запрос API с полем lamp); serial null — как в настройках.</summary>
        public T WithTarget<T>(string serial, Func<T> f)
        {
            string prev = lampOverride;
            lampOverride = serial;
            try { return f(); }
            finally { lampOverride = prev; }
        }

        void Raise() { if (Changed != null) Changed(this, EventArgs.Empty); }

        void UpdateStatus()
        {
            if (inactive) { SetStatus(InactiveStatus); return; }
            if (devs.Count == 0)
            {
                if (!statusError) SetStatus(delegate { return L.T("Лампа не найдена, ищу…", "Lamp not found, searching…"); });
                return;
            }
            string target = TargetSerial;
            if (Targets().Count == 0) { SetStatus(delegate { return string.Format(L.T("Выбранная лампа SN {0} не подключена", "The selected lamp SN {0} is not connected"), target); }); return; }
            if (devs.Count == 1)
            {
                DeviceInfo i = devs[0].Info;
                string sn = devs[0].Serial;
                SetStatus(delegate { return string.Format(L.T("{0} ({1}), SN {2}, прошивка {3}", "{0} ({1}), SN {2}, firmware {3}"), i.ProductName, i.ModelName, sn, i.FirmwareVersion); });
                return;
            }
            int count = devs.Count;
            SetStatus(delegate
            {
                return string.Format(L.T("Подключено ламп: {0}. {1}", "Lamps connected: {0}. {1}"), count,
                    target == "" ? L.T("Команды идут всем сразу.", "Commands go to all of them.") : string.Format(L.T("Команды идут лампе SN {0}.", "Commands go to lamp SN {0}."), target));
            });
        }

        void Fail(LightBarDevice d, Exception ex)
        {
            bool many = devs.Count > 1;
            string sn = d.Serial, msg = ex.Message;
            SetStatus(delegate { return many ? string.Format(L.T("Ошибка, лампа SN {0}: {1}", "Error, lamp SN {0}: {1}"), sn, msg) : L.T("Ошибка: ", "Error: ") + msg; }, true);
        }

        /// <summary>Сменился язык: строка состояния перечитывается сама, окну достаточно обновиться.</summary>
        public void LanguageChanged() { Raise(); }

        // ---------- подключение ----------
        void DropDevice(LightBarDevice d)
        {
            devs.Remove(d);
            try { d.Dispose(); } catch { }
        }

        void DropAll()
        {
            foreach (LightBarDevice d in devs.ToArray()) DropDevice(d);
        }

        /// <summary>Открыть лампы, которых ещё нет в списке.</summary>
        void OpenNew()
        {
            List<string> known = devs.ConvertAll(delegate(LightBarDevice d) { return d.Info.DevicePath; });
            try
            {
                seenPaths = LightBarDevice.DevicePaths();
                devs.AddRange(LightBarDevice.OpenAll(known));
            }
            catch (Exception ex) { string msg = ex.Message; SetStatus(delegate { return L.T("Ошибка поиска лампы: ", "Error looking for the lamp: ") + msg; }, true); }
            devs.Sort(delegate(LightBarDevice a, LightBarDevice b) { return string.Compare(a.Serial, b.Serial, StringComparison.OrdinalIgnoreCase); });
        }

        /// <summary>Закрыть все дескрипторы и найти лампы заново. true — есть целевая лампа.</summary>
        public bool Connect()
        {
            DropAll();
            if (inactive) { SetStatus(InactiveStatus); Raise(); return false; }
            SetStatus(delegate { return ""; });
            OpenNew();
            UpdateStatus();
            if (devs.Count == 0) reconnectTimer.Start();
            Raise();
            return Connected;
        }

        /// <summary>Раз в 3 секунды: подключили новую лампу или отключили старую? Лампам при этом ничего
        /// не отправляется — только перечисление устройств.</summary>
        void ScanForChanges()
        {
            if (inactive || devs.Count == 0) return;   // без ламп поиском занят reconnectTimer
            List<string> now;
            try { now = LightBarDevice.DevicePaths(); }
            catch { return; }
            if (SamePaths(now, seenPaths)) return;
            foreach (LightBarDevice d in devs.ToArray())
                if (!now.Exists(delegate(string p) { return string.Equals(p, d.Info.DevicePath, StringComparison.OrdinalIgnoreCase); }))
                    DropDevice(d);
            OpenNew();
            DarkenNewWhileAutoOff();
            UpdateStatus();
            if (devs.Count == 0) reconnectTimer.Start();
            Raise();
        }

        /// <summary>Лампу подключили, пока остальные погашены блокировкой или сном: погасить и её,
        /// а её свет вернуть вместе со всеми.</summary>
        void DarkenNewWhileAutoOff()
        {
            if (!autoOff) return;
            List<LightBarDevice> fresh = devs.FindAll(delegate(LightBarDevice d) { return !autoSaved.ContainsKey(d.Serial); });
            if (fresh.Count == 0) return;
            Dictionary<string, LightState> cur = ReadStates(fresh);
            foreach (KeyValuePair<string, LightState> kv in cur) autoSaved[kv.Key] = kv.Value;
            FadeEach(cur, Same(cur, Dark()), Fade);
        }

        static bool SamePaths(List<string> a, List<string> b)
        {
            if (a.Count != b.Count) return false;
            foreach (string p in a)
                if (!b.Exists(delegate(string q) { return string.Equals(p, q, StringComparison.OrdinalIgnoreCase); })) return false;
            return true;
        }

        /// <summary>Действие с одной лампой; при ошибке — переоткрыть её и повторить один раз.</summary>
        bool RunOne(LightBarDevice d, Action<LightBarDevice> action)
        {
            try { action(d); return true; }
            catch (Exception ex)
            {
                Fail(d, ex);
                string sn = d.Serial;
                DropDevice(d);
                OpenNew();
                LightBarDevice again = BySerial(sn);
                if (again == null) return false;
                try { action(again); return true; }
                catch (Exception ex2) { Fail(again, ex2); DropDevice(again); return false; }
            }
        }

        bool EnsureConnected()
        {
            if (inactive) { SetStatus(InactiveStatus); return false; }
            if (devs.Count == 0 && !Connect()) return false;
            if (Targets().Count == 0) { UpdateStatus(); return false; }
            return true;
        }

        /// <summary>Выполнить действие с каждой целевой лампой; при ошибке — переподключиться и повторить
        /// один раз. true — получилось со всеми.</summary>
        public bool Run(Action<LightBarDevice> action)
        {
            if (!EnsureConnected()) return false;
            bool all = true;
            foreach (LightBarDevice d in Targets()) all &= RunOne(d, action);
            if (!all) { reconnectTimer.Start(); Raise(); }
            return all;
        }

        /// <summary>Свет главной лампы; null — недоступна.</summary>
        public LightState ReadState()
        {
            if (!EnsureConnected()) return null;
            LightState s = null;
            RunOne(Targets()[0], delegate(LightBarDevice d) { s = d.GetState(); });
            return s;
        }

        /// <summary>Свет каждой лампы из списка по серийному номеру; лампы, которые не ответили, пропущены.</summary>
        Dictionary<string, LightState> ReadStates(List<LightBarDevice> list)
        {
            Dictionary<string, LightState> res = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
            foreach (LightBarDevice d in list)
            {
                string sn = d.Serial;
                LightState s = null;
                if (RunOne(d, delegate(LightBarDevice x) { s = x.GetState(); }) && s != null) res[sn] = s;
            }
            return res;
        }

        /// <summary>Плавный переход сразу на нескольких лампах (по серийным номерам): from — откуда
        /// (нет записи — сразу в цель), to — куда. Лампы с ошибкой закрываются и ищутся заново.
        /// Возвращает серийные номера ламп, где переход прошёл.</summary>
        List<string> FadeEach(Dictionary<string, LightState> from, Dictionary<string, LightState> to, int fadeMs)
        {
            List<LightBarDevice> list = new List<LightBarDevice>();
            List<LightState> f = new List<LightState>(), t = new List<LightState>();
            foreach (KeyValuePair<string, LightState> kv in to)
            {
                LightBarDevice d = BySerial(kv.Key);
                if (d == null) continue;
                LightState fs;
                list.Add(d);
                f.Add(from.TryGetValue(kv.Key, out fs) ? fs : null);
                t.Add(kv.Value);
            }
            List<string> ok = new List<string>();
            if (list.Count == 0) return ok;
            Dictionary<LightBarDevice, Exception> failed = LightBarDevice.FadeAll(list, f, t, fadeMs);
            foreach (LightBarDevice d in list)
            {
                Exception ex;
                if (failed.TryGetValue(d, out ex)) { Fail(d, ex); DropDevice(d); }
                else ok.Add(d.Serial);
            }
            if (failed.Count > 0) { OpenNew(); reconnectTimer.Start(); }
            return ok;
        }

        static Dictionary<string, LightState> Same(Dictionary<string, LightState> keys, LightState value)
        {
            Dictionary<string, LightState> res = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
            foreach (string k in keys.Keys) res[k] = value;
            return res;
        }

        void OnReconnectTick()
        {
            if (inactive) { reconnectTimer.Stop(); return; }
            if (devs.Count == 0) { Connect(); if (devs.Count == 0) return; }
            DarkenNewWhileAutoOff();
            // подключились: если ждём восстановления после сна — пробуем
            if (pendingRestore.Count > 0) TryRestore();
            if (devs.Count > 0 && pendingRestore.Count == 0) reconnectTimer.Stop();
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

        /// <summary>Главная лампа светит — выключить целевые лампы, иначе включить.</summary>
        public void TogglePower()
        {
            LightState cur = ReadState();
            if (cur == null) return;
            if (cur.IsDark) TurnOn(Fade); else TurnOff(Fade);
        }

        /// <summary>Включить погашенные целевые лампы: каждой вернуть её свет до выключения
        /// (или первый пресет).</summary>
        public bool TurnOn(int fadeMs)
        {
            if (!EnsureConnected()) return false;
            List<LightBarDevice> list = Targets();
            Dictionary<string, LightState> cur = ReadStates(list), to = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, LightState> kv in cur)
            {
                if (!kv.Value.IsDark) continue;
                LightState target;
                if (!manualSaved.TryGetValue(kv.Key, out target) || target == null || target.IsDark)
                {
                    PresetData p = settings.Presets.Count > 0 ? settings.Presets[0] : new PresetData("", 60, 5000, RgbEffect.Off, 0, 0, 0);
                    target = p.ToState();
                }
                to[kv.Key] = target;
            }
            List<string> ok = FadeEach(cur, to, fadeMs);
            foreach (string sn in ok) manualSaved.Remove(sn);
            Raise();
            return cur.Count == list.Count && ok.Count == to.Count;
        }

        /// <summary>Выключить целевые лампы, запомнив свет каждой.</summary>
        public bool TurnOff(int fadeMs)
        {
            if (!EnsureConnected()) return false;
            List<LightBarDevice> list = Targets();
            Dictionary<string, LightState> cur = ReadStates(list);
            foreach (KeyValuePair<string, LightState> kv in cur)
                if (!kv.Value.IsDark) manualSaved[kv.Key] = kv.Value;
            List<string> ok = FadeEach(cur, Same(cur, Dark()), fadeMs);
            Raise();
            return cur.Count == list.Count && ok.Count == cur.Count;
        }

        /// <summary>Плавно перевести все целевые лампы в одно состояние.</summary>
        public bool ApplyState(LightState target, int fadeMs)
        {
            if (!EnsureConnected()) return false;
            List<LightBarDevice> list = Targets();
            Dictionary<string, LightState> cur = ReadStates(list), to = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
            foreach (LightBarDevice d in list) to[d.Serial] = target;
            List<string> ok = FadeEach(cur, to, fadeMs);
            foreach (string sn in ok) manualSaved.Remove(sn);
            Raise();
            return ok.Count == list.Count;
        }

        public void ApplyPreset(PresetData p)
        {
            ApplyState(p.ToState(), Fade);
        }

        // ---------- сеанс Windows ----------
        /// <summary>Проверить, на консоли ли наш сеанс, и обработать переход. Зовётся раз в секунду
        /// и при событиях смены сеанса.</summary>
        public void CheckSession()
        {
            bool active = SessionInfo.IsActiveConsole;
            if (!active && !inactive)
            {
                // запомнить свой свет, пока лампы ещё наши; если они погашены блокировкой — свет до блокировки
                Dictionary<string, LightState> mine = autoOff
                    ? new Dictionary<string, LightState>(autoSaved, StringComparer.OrdinalIgnoreCase)
                    : ReadStates(new List<LightBarDevice>(devs));
                inactive = true;
                inactiveSaved = mine;
                pendingRestore.Clear();
                lockTimer.Stop();
                reconnectTimer.Stop();
                DropAll();
                SetStatus(InactiveStatus);
                Raise();
            }
            else if (active && inactive)
            {
                inactive = false;
                Dictionary<string, LightState> mine = inactiveSaved;
                inactiveSaved = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
                Connect();
                if (ShouldBeOff)
                {
                    // вернулись на экран блокировки: погасить, а после разблокировки вернуть свой свет
                    if (!autoOff) { autoSaved = mine; autoOff = true; }
                    Dictionary<string, LightState> cur = ReadStates(new List<LightBarDevice>(devs)), lit = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, LightState> kv in cur) if (!kv.Value.IsDark) lit[kv.Key] = kv.Value;
                    FadeEach(lit, Same(lit, Dark()), Fade);
                    SetStatus(delegate { return L.T("Лампа погашена автоматически (блокировка)", "Lamp turned off automatically (lock)"); });
                }
                else
                {
                    autoOff = false;
                    autoSaved.Clear();
                    if (mine.Count > 0) { pendingRestore = mine; restoreAttempts = 0; TryRestore(); }
                }
                RestoreAfterShutdown();   // копия запустилась в чужом сеансе и ещё не вернула свет после выключения
                Raise();
            }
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

        void Evaluate()
        {
            if (inactive) return;   // не наш компьютер сейчас; при возвращении CheckSession всё пересчитает
            if (ShouldBeOff && !autoOff)
            {
                // все лампы, а не только целевые: автоматика гасит всё
                if (devs.Count == 0) Connect();
                Dictionary<string, LightState> cur = ReadStates(new List<LightBarDevice>(devs));
                autoSaved = cur;
                autoOff = true;
                pendingRestore.Clear();
                FadeEach(cur, Same(cur, Dark()), Fade);
                bool sleep = suspended;
                SetStatus(delegate { return sleep ? L.T("Лампа погашена автоматически (сон)", "Lamp turned off automatically (sleep)") : L.T("Лампа погашена автоматически (блокировка)", "Lamp turned off automatically (lock)"); });
                Raise();
            }
            else if (!ShouldBeOff && autoOff)
            {
                autoOff = false;
                pendingRestore = autoSaved;
                autoSaved = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
                restoreAttempts = 0;
                TryRestore();
            }
        }

        void TryRestore()
        {
            if (pendingRestore.Count == 0) return;
            // после сна USB может появиться не сразу — пробуем до ~30 секунд; старые дескрипторы после сна недействительны
            DropAll();
            OpenNew();
            Dictionary<string, LightState> ready = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, LightState> kv in pendingRestore) if (BySerial(kv.Key) != null) ready[kv.Key] = kv.Value;
            if (ready.Count > 0)
            {
                Dictionary<string, LightState> cur = ReadStates(devs.FindAll(delegate(LightBarDevice d) { return ready.ContainsKey(d.Serial); }));
                foreach (string sn in FadeEach(cur, ready, Fade)) pendingRestore.Remove(sn);
            }
            if (pendingRestore.Count == 0) UpdateStatus();
            else if (++restoreAttempts < 15) reconnectTimer.Start();
            else { pendingRestore.Clear(); SetStatus(delegate { return L.T("Не удалось вернуть свет: лампа не появилась за 30 секунд", "Could not restore the light: the lamp did not appear within 30 seconds"); }, true); }
            Raise();
        }

        // ---------- завершение работы Windows ----------
        // Лампа питается от USB, и при выключенном ErP USB остаётся под напряжением: без этого лампа
        // светила бы всю ночь после выключения компьютера.
        bool shutdownOff;
        const int ShutdownFadeMax = 500;   // Windows ждёт ответа программ несколько секунд — укладываемся в доли

        /// <summary>Windows начинает завершение работы или перезагрузку: погасить все лампы, а их свет
        /// записать в настройки, чтобы вернуть при следующем запуске программы. Свет записывается до
        /// перехода: если Windows закроет программу посреди него, вернуть всё равно будет что.</summary>
        public void OnShutdownStarting()
        {
            if (!settings.OffOnShutdown || inactive || shutdownOff) return;
            shutdownOff = true;
            lockTimer.Stop();
            reconnectTimer.Stop();
            pendingRestore.Clear();
            if (devs.Count == 0) OpenNew();
            Dictionary<string, LightState> cur = ReadStates(new List<LightBarDevice>(devs));
            Dictionary<string, LightState> lit = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
            List<SavedLight> saved = new List<SavedLight>();
            foreach (KeyValuePair<string, LightState> kv in cur)
            {
                LightState before;
                // погашенные блокировкой или сном: вернуть их свет до этого
                if (autoOff && autoSaved.TryGetValue(kv.Key, out before) && before != null && !before.IsDark)
                    saved.Add(new SavedLight(kv.Key, before));
                else if (!kv.Value.IsDark)
                    saved.Add(new SavedLight(kv.Key, kv.Value));
                if (!kv.Value.IsDark) lit[kv.Key] = kv.Value;
            }
            settings.ShutdownSaved = saved;
            settings.Save();
            FadeEach(lit, Same(lit, Dark()), Math.Min(Fade, ShutdownFadeMax));
            SetStatus(delegate { return L.T("Лампа погашена: Windows завершает работу", "Lamp turned off: Windows is shutting down"); });
            Raise();
        }

        /// <summary>Завершение работы отменили (другая программа не дала или пользователь передумал):
        /// вернуть свет сразу.</summary>
        public void OnShutdownCancelled()
        {
            if (!shutdownOff) return;
            shutdownOff = false;
            RestoreAfterShutdown();
        }

        /// <summary>Вернуть свет ламп, погашенных при прошлом завершении работы. Зовётся при запуске
        /// программы. Лампы, которые ещё не появились, ждём до ~30 секунд, как после сна.</summary>
        public void RestoreAfterShutdown()
        {
            if (inactive || settings.ShutdownSaved.Count == 0) return;   // чужой сеанс: вернём, когда станет нашим
            Dictionary<string, LightState> want = new Dictionary<string, LightState>(StringComparer.OrdinalIgnoreCase);
            foreach (SavedLight l in settings.ShutdownSaved) want[l.Serial] = l.ToState();
            settings.ShutdownSaved = new List<SavedLight>();
            settings.Save();
            if (autoOff)
            {
                // компьютер заблокирован: свет вернётся вместе с остальным после разблокировки
                foreach (KeyValuePair<string, LightState> kv in want) autoSaved[kv.Key] = kv.Value;
                return;
            }
            foreach (KeyValuePair<string, LightState> kv in want) pendingRestore[kv.Key] = kv.Value;
            restoreAttempts = 0;
            TryRestore();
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
        ComboBox cmbEffect, cmbPreset, cmbLamp;
        // серийные номера пунктов cmbLamp ("" — все лампы) и то, из чего список построен
        readonly List<string> lampChoices = new List<string>();
        string lampListKey;
        Button btnColor, btnPower;
        Panel pnlSwatch;
        CheckBox chkTray, chkAutostart, chkOffLock, chkOffSleep, chkOffShutdown, chkFade, chkApi;
        NumericUpDown numFade, numPort;
        Label lblApi;
        readonly ApiServer api;

        Color rgbColor = Color.Red;
        bool updatingUi, exiting;
        readonly System.Windows.Forms.Timer whiteTimer = new System.Windows.Forms.Timer();
        readonly bool startHidden;

        static readonly RgbEffect[] EffectOrder = { RgbEffect.Off, RgbEffect.Static, RgbEffect.Breath, RgbEffect.Strobe, RgbEffect.Cycle, RgbEffect.Rainbow };
        static string[] EffectNames
        {
            get
            {
                return new[] { L.T("Выкл", "Off"), L.T("Статичный цвет", "Static color"), L.T("Дыхание", "Breathing"),
                               L.T("Стробоскоп", "Strobe"), L.T("Цикл цветов", "Color cycle"), L.T("Радуга", "Rainbow") };
            }
        }
        ComboBox cmbLang;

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
        /// <summary>Пересобрать окно на текущем языке: элементы создаются заново, лампам ничего не отправляется.</summary>
        void RebuildUi()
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
                RebuildTrayMenu();
                UpdateApi();
                RefreshFromLamp();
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

            GroupBox gSet = Group(L.T("Настройки", "Settings"), ref y, 192);
            chkTray = Check(gSet, L.T("Иконка в трее (крестик сворачивает в трей)", "Tray icon (the close button minimizes to the tray)"), 22, settings.TrayEnabled);
            chkAutostart = Check(gSet, L.T("Запускать вместе с Windows", "Start with Windows"), 44, settings.StartWithWindows);
            chkOffLock = Check(gSet, L.T("Гасить лампу при блокировке ПК", "Turn the lamp off when the PC is locked"), 66, settings.OffOnLock);
            chkOffSleep = Check(gSet, L.T("Гасить лампу при сне ПК", "Turn the lamp off when the PC sleeps"), 88, settings.OffOnSleep);
            chkOffShutdown = Check(gSet, L.T("Гасить лампу при выключении и перезагрузке ПК", "Turn the lamp off on PC shutdown and restart"), 110, settings.OffOnShutdown);
            chkFade = Check(gSet, L.T("Плавное включение и выключение, мс:", "Smooth on and off, ms:"), 132, settings.FadeEnabled);
            chkFade.Width = 250;
            numFade = new NumericUpDown { Left = 266, Top = 132, Width = 70, Minimum = 50, Maximum = 3000, Increment = 50,
                                          Value = Math.Max(50, Math.Min(3000, settings.FadeMs)), Enabled = settings.FadeEnabled };
            gSet.Controls.Add(numFade);
            EventHandler onSet = delegate { OnSettingsUi(); };
            chkTray.CheckedChanged += onSet; chkAutostart.CheckedChanged += onSet;
            chkOffLock.CheckedChanged += onSet; chkOffSleep.CheckedChanged += onSet; chkOffShutdown.CheckedChanged += onSet;
            chkFade.CheckedChanged += onSet; numFade.ValueChanged += onSet;
            gSet.Controls.Add(new Label { Text = L.T("Язык:", "Language:"), Left = 12, Top = 164, Width = 70 });
            cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 84, Top = 160, Width = 160 };
            foreach (string l in L.Settings) cmbLang.Items.Add(L.SettingName(l));
            cmbLang.SelectedIndex = Math.Max(0, Array.IndexOf(L.Settings, settings.Language));
            cmbLang.SelectedIndexChanged += delegate { if (!updatingUi) OnLanguageUi(); };
            gSet.Controls.Add(cmbLang);

            GroupBox gApi = Group("API", ref y, 78);
            chkApi = Check(gApi, L.T("Локальный API: http://127.0.0.1:", "Local API: http://127.0.0.1:"), 22, settings.ApiEnabled);
            chkApi.Width = 200;
            numPort = new NumericUpDown { Left = 214, Top = 22, Width = 70, Minimum = 1024, Maximum = 65535, Value = settings.ApiPort };
            gApi.Controls.Add(numPort);
            Button btnKeys = new Button { Text = L.T("Ключи…", "Keys…"), Left = 312, Top = 21, Width = 100 };
            btnKeys.Click += delegate { using (KeysForm f = new KeysForm(settings, delegate { UpdateApi(); })) f.ShowDialog(this); };
            gApi.Controls.Add(btnKeys);
            lblApi = new Label { Left = 12, Top = 52, Width = 400, ForeColor = SystemColors.GrayText };
            gApi.Controls.Add(lblApi);
            chkApi.CheckedChanged += onSet;
            numPort.ValueChanged += onSet;

            btnPower = new Button { Text = PowerText(false), Left = 10, Top = y + 4, Width = 160, Height = 30 };
            btnPower.Click += delegate { lamp.TogglePower(); };
            Controls.Add(btnPower);
            Button btnRefresh = new Button { Text = L.T("Обновить", "Refresh"), Left = 180, Top = y + 4, Width = 90, Height = 30 };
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
            ToolStripMenuItem open = new ToolStripMenuItem(L.T("Открыть", "Open"), null, delegate { ShowMain(); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            trayMenu.Items.Add(open);
            trayMenu.Items.Add(new ToolStripSeparator());
            bool dark = lamp.Connected && lamp.IsLampDark();
            trayMenu.Items.Add(new ToolStripMenuItem(PowerText(dark), null, delegate { lamp.TogglePower(); }) { Enabled = lamp.Connected });
            ToolStripMenuItem presets = new ToolStripMenuItem(L.T("Пресеты", "Presets")) { Enabled = lamp.Connected };
            foreach (PresetData p in settings.Presets)
            {
                PresetData pp = p;
                presets.DropDownItems.Add(new ToolStripMenuItem(p.Name, null, delegate { lamp.ApplyPreset(pp); }));
            }
            trayMenu.Items.Add(presets);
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
                trayMenu.Items.Add(which);
            }
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem(L.T("Гасить при блокировке", "Turn off when locked"), null, delegate { chkOffLock.Checked = !chkOffLock.Checked; }) { Checked = settings.OffOnLock });
            trayMenu.Items.Add(new ToolStripMenuItem(L.T("Гасить при сне", "Turn off during sleep"), null, delegate { chkOffSleep.Checked = !chkOffSleep.Checked; }) { Checked = settings.OffOnSleep });
            trayMenu.Items.Add(new ToolStripMenuItem(L.T("Гасить при выключении ПК", "Turn off at PC shutdown"), null, delegate { chkOffShutdown.Checked = !chkOffShutdown.Checked; }) { Checked = settings.OffOnShutdown });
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
        const int WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
        const long ENDSESSION_LOGOFF = 0x80000000;

        /// <summary>Завершение работы и перезагрузка. WM_QUERYENDSESSION приходит всем окнам верхнего
        /// уровня, и скрытому окну программы в трее тоже, в его потоке, поэтому лампы гасятся прямо
        /// здесь, до ответа Windows. Принудительное завершение (shutdown /f) WM_QUERYENDSESSION не шлёт,
        /// тогда гасим по WM_ENDSESSION. Выход из учётной записи (ENDSESSION_LOGOFF) лампу не гасит.</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_QUERYENDSESSION || m.Msg == WM_ENDSESSION)
            {
                bool logoff = (m.LParam.ToInt64() & ENDSESSION_LOGOFF) != 0;
                bool ending = m.Msg == WM_QUERYENDSESSION || m.WParam != IntPtr.Zero;
                try
                {
                    if (!ending) lamp.OnShutdownCancelled();
                    else if (!logoff) lamp.OnShutdownStarting();
                }
                catch { }   // завершению работы мешать нельзя ни при какой ошибке
            }
            base.WndProc(ref m);
        }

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
        /// <summary>Список ламп в окне. Перестраивается, только когда изменился набор ламп или выбор:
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

        void RefreshFromLamp()
        {
            RebuildLampList();
            lblStatus.Text = lamp.Status;
            bool ok = lamp.Connected;
            foreach (Control c in new Control[] { trkBright, trkKelvin, cmbEffect, btnColor, btnPower, cmbPreset })
                c.Enabled = ok;
            if (!ok) { tray.Icon = iconOff; tray.Text = L.T("LightBar — лампа не найдена", "LightBar — lamp not found"); return; }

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
            tray.Icon = dark ? iconOff : iconOn;
            string t = dark ? L.T("LightBar — выключена", "LightBar — off") : string.Format("LightBar — {0} %, {1} K", trkBright.Value, trkKelvin.Value);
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
            btnPower.Text = PowerText(dark);
            tray.Icon = dark ? iconOff : iconOn;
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
            string name = Prompt(L.T("Название пресета:", "Preset name:"), SelectedPreset != null ? SelectedPreset.Name : L.T("Мой пресет", "My preset"));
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

        string Prompt(string text, string value) { return Dialogs.Prompt(this, text, value); }

        // ---------------- настройки ----------------
        void OnSettingsUi()
        {
            bool autostartChanged = settings.StartWithWindows != chkAutostart.Checked;
            settings.TrayEnabled = chkTray.Checked;
            settings.StartWithWindows = chkAutostart.Checked;
            settings.OffOnLock = chkOffLock.Checked;
            settings.OffOnSleep = chkOffSleep.Checked;
            settings.OffOnShutdown = chkOffShutdown.Checked;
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
