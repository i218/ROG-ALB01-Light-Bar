// Настройки LightBar: settings.json рядом с exe (или файл, который даёт хаб), пресеты, запомненный свет. C# 5.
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
            get { return Path.Combine(ProgramFolder, "settings.json"); }
        }

        /// <summary>Папка exe этой программы. Не AppDomain.BaseDirectory: в хабе exe процесса — хаб, а эта сборка загружена из своей папки.</summary>
        public static string ProgramFolder
        {
            get
            {
                string loc = typeof(AppSettings).Assembly.Location;   // пусто, если сборку загрузили из байтов
                return string.IsNullOrEmpty(loc) ? AppDomain.CurrentDomain.BaseDirectory : Path.GetDirectoryName(loc);
            }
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
}
