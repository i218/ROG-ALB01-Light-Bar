// Лампы и автоматика без окна: подключение, выбор целевых ламп, вкл/выкл, блокировка, сон, выключение ПК. C# 5.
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

        /// <summary>Остановить таймеры и закрыть лампы, оставив их свет как есть: программа закрывается
        /// или отдаёт лампы другой копии (хабу или отдельному LightBar).</summary>
        public void Close()
        {
            sessionTimer.Stop();
            reconnectTimer.Stop();
            lockTimer.Stop();
            DropAll();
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
}
