// Ядро управления ROG Aura Monitor Light Bar (ALB01, USB 0B05:1AC8).
// Говорит с лампой напрямую HID-отчётами (см. docs/device.md), DLL производителя не нужна.
// Работает в 32- и 64-битном процессе. Написано под C# 5 (csc из .NET Framework 4).
using System;
using System.Collections.Generic;
using System.Text;

namespace LightBar
{
    public struct DeviceInfo
    {
        public string DevicePath;
        public string ProductName;
        public string ModelName;
        public string Manufacturer;
        public string SerialNumber;
        public string BootloaderVersion;
        public string FirmwareVersion;
        public byte ReportId;
    }

    public enum RgbEffect : byte
    {
        Off = 0, Static = 1, Breath = 2, Strobe = 3, Cycle = 4, Rainbow = 5, Software = 255
    }

    public class LightState
    {
        public byte Cold;    // канал 6500K
        public byte Warm;    // канал 2700K
        public RgbEffect Effect;
        public byte R, G, B;

        public LightState Clone() { return (LightState)MemberwiseClone(); }

        public bool IsDark
        {
            get
            {
                bool rgbDark = Effect == RgbEffect.Off ||
                    ((Effect == RgbEffect.Static || Effect == RgbEffect.Breath || Effect == RgbEffect.Strobe) && R == 0 && G == 0 && B == 0);
                return Cold == 0 && Warm == 0 && rgbDark;
            }
        }

        public override string ToString()
        {
            return string.Format("white={0}/{1} rgb={2} {3},{4},{5}", Cold, Warm, Effect, R, G, B);
        }
    }

    public class LightBarException : Exception
    {
        public int Code;
        public LightBarException(string what, int code)
            : base(string.Format(Msg.T("{0}: код ошибки {1}", "{0}: error code {1}"), what, code)) { Code = code; }
        public LightBarException(string message) : base(message) { Code = -1; }
    }

    public class LightBarDevice : IDisposable
    {
        public const int VendorId = 0x0B05;
        public const int ProductId = 0x1AC8;
        public const double PowerLimit = 0.7;                 // DisplayWidget Center даёт белому не больше 70%
        public const int MaxWhiteSum = 178;                   // floor(0.7 * 255)
        public const int MinKelvin = 2700, MaxKelvin = 6500;

        // ---------- протокол (docs/device.md) ----------
        const byte ReportId = 0xEC;
        const int ReportLength = 65;                          // Report ID + 64 байта
        const byte CmdSet = 0x35;                             // установить свет зоны
        const byte CmdGetLight = 0x31;                        // прочитать свет зоны
        const byte CmdGetEffect = 0x32;                       // прочитать эффект RGB
        const byte CmdGetOverPower = 0x42;
        const byte CmdBootloader = 0x01, CmdFirmware = 0x02, CmdModel = 0x08;
        const byte ReadFlag = 0x80;                           // второй отчёт запроса: команда | 0x80
        const byte ZoneRgb = 0, ZoneWhite = 1;
        const int ReplyTimeoutMs = 500;

        // Поиск ламп — один на процесс; обмен с лампой — под замком этой лампы, поэтому несколько
        // ламп можно вести одновременно (FadeAll), а одну лампу не перебивают из двух потоков.
        static readonly object EnumSync = new object();
        readonly object sync = new object();

        public readonly DeviceInfo Info;
        readonly HidDevice hid;
        public string Serial { get { return Info.SerialNumber; } }

        LightBarDevice(HidDevice h)
        {
            hid = h;
            DeviceInfo i = new DeviceInfo();
            i.DevicePath = h.Path;
            i.ProductName = h.GetProduct();
            i.Manufacturer = h.GetManufacturer();
            i.SerialNumber = h.GetSerial();
            i.ModelName = QueryString(CmdModel);
            i.BootloaderVersion = QueryString(CmdBootloader);
            i.FirmwareVersion = QueryString(CmdFirmware);
            i.ReportId = ReportId;
            Info = i;
        }

        public void Dispose() { lock (sync) hid.Dispose(); }

        // ---------- поиск ----------
        /// <summary>Пути HID всех подключённых ламп. Только перечисление: лампам ничего не отправляется.</summary>
        public static List<string> DevicePaths() { return HidDevice.FindPaths(VendorId, ProductId); }

        /// <summary>Открыть все лампы, кроме уже открытых (skipPaths): HID-интерфейс с VID/PID лампы и
        /// 65-байтными отчётами. Если лампы есть, но не открылась ни одна — исключение с причиной.</summary>
        public static List<LightBarDevice> OpenAll(ICollection<string> skipPaths)
        {
            return OpenAll(null, false, skipPaths);
        }

        static List<LightBarDevice> OpenAll(string serial, bool firstOnly)
        {
            return OpenAll(serial, firstOnly, null);
        }

        static List<LightBarDevice> OpenAll(string serial, bool firstOnly, ICollection<string> skipPaths)
        {
            List<LightBarDevice> res = new List<LightBarDevice>();
            Exception lastError = null;
            lock (EnumSync)
            {
                foreach (string path in HidDevice.FindPaths(VendorId, ProductId))
                {
                    if (skipPaths != null && Contains(skipPaths, path)) continue;
                    HidDevice h = null;
                    try
                    {
                        h = HidDevice.Open(path);
                        if (h.OutputLength != ReportLength || h.InputLength != ReportLength) { h.Dispose(); continue; }
                        LightBarDevice d = new LightBarDevice(h);
                        h = null;
                        if (!string.IsNullOrEmpty(serial) && !string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase)) { d.Dispose(); continue; }
                        res.Add(d);
                        if (firstOnly) break;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        if (h != null) h.Dispose();
                    }
                }
            }
            if (res.Count == 0 && lastError != null) throw lastError;   // лампа есть, но открыть не вышло — показать причину
            return res;
        }

        static bool Contains(ICollection<string> paths, string path)
        {
            foreach (string p in paths) if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static DeviceInfo[] Enumerate()
        {
            List<DeviceInfo> res = new List<DeviceInfo>();
            foreach (LightBarDevice d in OpenAll(null, false)) { res.Add(d.Info); d.Dispose(); }
            return res.ToArray();
        }

        /// <summary>Первая лампа (или с заданным серийным номером); null, если не найдена.</summary>
        public static LightBarDevice Find(string serial)
        {
            List<LightBarDevice> l = OpenAll(serial, true);
            return l.Count > 0 ? l[0] : null;
        }

        // ---------- обмен ----------
        byte[] NewReport()
        {
            byte[] r = new byte[ReportLength];
            r[0] = ReportId;
            return r;
        }

        /// <summary>EC 35 zone 00 00 mode 00 00 01 a b c</summary>
        void Send(byte zone, byte mode, byte a, byte b, byte c)
        {
            byte[] r = NewReport();
            r[1] = CmdSet; r[2] = zone; r[5] = mode; r[8] = 0x01;
            r[9] = a; r[10] = b; r[11] = c;
            hid.SetOutputReport(r);
        }

        /// <summary>Запрос: очистить очередь, отправить «cmd arg» и «cmd|0x80 arg», дождаться ответа «EC cmd …».</summary>
        byte[] Query(byte cmd, byte arg)
        {
            hid.FlushQueue();
            byte[] r = NewReport();
            r[1] = cmd; r[2] = arg;
            hid.SetOutputReport(r);
            r[1] = (byte)(cmd | ReadFlag);
            hid.SetOutputReport(r);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(ReplyTimeoutMs);
            while (true)
            {
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                byte[] a = left > 0 ? hid.ReadReport(left) : null;
                if (a == null) throw new LightBarException(string.Format(Msg.T("Лампа не ответила на запрос 0x{0:X2}", "The lamp did not answer request 0x{0:X2}"), cmd));
                if (a.Length >= ReportLength && a[0] == ReportId && a[1] == cmd) return a;
            }
        }

        string QueryString(byte cmd)
        {
            byte[] a = Query(cmd, 0);
            int end = 2;
            while (end < a.Length && a[end] != 0) end++;
            return Encoding.ASCII.GetString(a, 2, end - 2);
        }

        void WriteWhite(byte cold, byte warm) { Send(ZoneWhite, 1, cold, warm, 0); }

        // ---------- пересчёт белого ----------
        // Та же формула, что ScreenLightBarHid.ComputeCtValues в DisplayWidget Center (gamma = 1, gain = 1):
        // total = яркость*0.7/100*255; cold = total*(K-2700)/3800; warm = total - cold; дробь отбрасывается.
        public static void WhiteToChannels(int brightness, int kelvin, out byte cold, out byte warm)
        {
            brightness = Math.Max(0, Math.Min(100, brightness));
            kelvin = Math.Max(MinKelvin, Math.Min(MaxKelvin, kelvin));
            if (brightness == 0) { cold = 0; warm = 0; return; }
            float br = (float)(PowerLimit * brightness);
            float total = br / 100f * 255f;
            float c = total * (kelvin - 2700) / 3800f;
            if (c > total) c = total;
            float w = total - c;
            cold = (byte)Math.Floor(c);
            warm = (byte)Math.Floor(w);
        }

        public static void ChannelsToWhite(byte cold, byte warm, out int brightness, out int kelvin)
        {
            int total = cold + warm;
            if (total == 0) { brightness = 0; kelvin = 5000; return; }
            brightness = (int)Math.Round(total / (PowerLimit * 255.0) * 100.0);
            brightness = Math.Max(1, Math.Min(100, brightness));
            kelvin = (int)Math.Round(2700 + 3800.0 * cold / total);
        }

        // ---------- чтение ----------
        public LightState GetState()
        {
            lock (sync)
            {
                LightState s = new LightState();
                byte[] w = Query(CmdGetLight, ZoneWhite);
                s.Cold = w[10]; s.Warm = w[11];
                byte[] c = Query(CmdGetLight, ZoneRgb);
                s.R = c[10]; s.G = c[11]; s.B = c[12];
                s.Effect = (RgbEffect)Query(CmdGetEffect, 0)[6];
                return s;
            }
        }

        public bool IsOverPower()
        {
            lock (sync) return Query(CmdGetOverPower, 1)[2] != 0;
        }

        // ---------- запись ----------
        public void SetWhiteChannels(byte cold, byte warm)
        {
            if (cold + warm > MaxWhiteSum)
                throw new LightBarException(string.Format(Msg.T("Сумма каналов {0} больше лимита {1}", "Channel sum {0} is over the limit {1}"), cold + warm, MaxWhiteSum));
            lock (sync) WriteWhite(cold, warm);
        }

        public void SetWhite(int brightness, int kelvin)
        {
            byte c, w;
            WhiteToChannels(brightness, kelvin, out c, out w);
            SetWhiteChannels(c, w);
        }

        /// <summary>
        /// RGB. Лампа показывает RGB, только если перед ним пришла команда белого света,
        /// поэтому текущий белый отправляется заново (так же делает DisplayWidget Center).
        /// </summary>
        public void SetRgb(RgbEffect effect, byte r, byte g, byte b)
        {
            lock (sync)
            {
                byte[] w = Query(CmdGetLight, ZoneWhite);
                WriteWhite(w[10], w[11]);
                SendRgb(effect, r, g, b);
            }
        }

        void SendRgb(RgbEffect effect, byte r, byte g, byte b)
        {
            switch (effect)
            {
                case RgbEffect.Static:
                case RgbEffect.Breath:
                case RgbEffect.Strobe: Send(ZoneRgb, (byte)effect, r, g, b); break;
                case RgbEffect.Cycle:
                case RgbEffect.Rainbow: Send(ZoneRgb, (byte)effect, 0, 0, 0); break;
                default: Send(ZoneRgb, (byte)RgbEffect.Static, 0, 0, 0); break;   // Off: как «Dark» в DWC
            }
        }

        /// <summary>Белый, затем RGB — в правильном порядке.</summary>
        public void Apply(LightState s)
        {
            lock (sync)
            {
                if (s.Cold + s.Warm > MaxWhiteSum) throw new LightBarException(Msg.T("Сумма белых каналов больше лимита", "White channel sum is over the limit"));
                WriteWhite(s.Cold, s.Warm);
                SendRgb(s.Effect, s.R, s.G, s.B);
            }
        }

        public void TurnOff()
        {
            lock (sync)
            {
                WriteWhite(0, 0);
                SendRgb(RgbEffect.Off, 0, 0, 0);
            }
        }

        // ---------- плавные переходы ----------
        const double Gamma = 2.2;      // переход идёт в перцептивной шкале, чтобы угасание выглядело равномерным
        const int StepMs = 12;         // запись белого ~3 мс, белого с RGB ~6 мс

        static bool HasColor(RgbEffect fx)
        {
            return fx == RgbEffect.Static || fx == RgbEffect.Breath || fx == RgbEffect.Strobe;
        }

        static byte Mix(byte a, byte b, double t)
        {
            if (a == b) return a;
            double pa = Math.Pow(a / 255.0, 1.0 / Gamma), pb = Math.Pow(b / 255.0, 1.0 / Gamma);
            double v = Math.Pow(pa + (pb - pa) * t, Gamma) * 255.0;
            return (byte)Math.Max(0, Math.Min(255, Math.Round(v)));
        }

        /// <summary>Плавный переход из текущего состояния лампы в target.</summary>
        public void FadeTo(LightState target, int durationMs)
        {
            lock (sync) FadeTo(GetState(), target, durationMs);
        }

        /// <summary>
        /// Плавный переход from → target за durationMs. Белый и статичный цвет RGB меняются по шагам;
        /// анимированные эффекты на время перехода замирают (или выключаются), а целевой эффект
        /// включается в конце. Каждый шаг: сначала белый, потом RGB.
        /// </summary>
        public void FadeTo(LightState from, LightState target, int durationMs)
        {
            Dictionary<LightBarDevice, Exception> failed = FadeAll(new[] { this }, new[] { from }, new[] { target }, durationMs);
            foreach (Exception ex in failed.Values) throw ex;
        }

        /// <summary>
        /// Плавный переход сразу на нескольких лампах: devs[i] из from[i] в to[i], шаги идут вместе.
        /// Лампа, на которой случилась ошибка, выбывает, остальные доходят до конца. Возвращает
        /// выбывшие лампы с причиной; пустой словарь — всё прошло.
        /// </summary>
        public static Dictionary<LightBarDevice, Exception> FadeAll(IList<LightBarDevice> devs, IList<LightState> from, IList<LightState> to, int durationMs)
        {
            foreach (LightState s in to)
                if (s.Cold + s.Warm > MaxWhiteSum) throw new LightBarException(Msg.T("Сумма белых каналов больше лимита", "White channel sum is over the limit"));
            Dictionary<LightBarDevice, Exception> failed = new Dictionary<LightBarDevice, Exception>();
            int n = devs.Count, locked = 0;
            try
            {
                for (; locked < n; locked++) System.Threading.Monitor.Enter(devs[locked].sync);
                FadePlan[] plans = new FadePlan[n];
                bool stepping = false;
                for (int i = 0; i < n; i++)
                {
                    try { plans[i] = durationMs > 0 && from[i] != null ? devs[i].BeginFade(from[i], to[i]) : null; }
                    catch (Exception ex) { failed[devs[i]] = ex; }
                    stepping |= plans[i] != null;
                }

                if (stepping)
                {
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    while (true)
                    {
                        double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / durationMs);
                        double e = t * t * (3 - 2 * t);   // smoothstep: мягкий старт и финиш
                        for (int i = 0; i < n; i++)
                        {
                            if (plans[i] == null || failed.ContainsKey(devs[i])) continue;
                            try { plans[i].Step(e); }
                            catch (Exception ex) { failed[devs[i]] = ex; }
                        }
                        if (t >= 1.0) break;
                        System.Threading.Thread.Sleep(StepMs);
                    }
                }

                // финальное состояние точно, включая целевой эффект
                for (int i = 0; i < n; i++)
                {
                    if (failed.ContainsKey(devs[i])) continue;
                    try { devs[i].Apply(to[i]); }
                    catch (Exception ex) { failed[devs[i]] = ex; }
                }
            }
            finally
            {
                for (int i = locked - 1; i >= 0; i--) System.Threading.Monitor.Exit(devs[i].sync);
            }
            return failed;
        }

        /// <summary>Шаги перехода одной лампы (под её замком).</summary>
        sealed class FadePlan
        {
            public LightBarDevice Dev;
            public LightState From, To;
            public byte R0, G0, B0, R1, G1, B1;
            public bool RgbAnimates;

            public void Step(double e)
            {
                byte c = Mix(From.Cold, To.Cold, e), w = Mix(From.Warm, To.Warm, e);
                if (c + w > MaxWhiteSum) w = (byte)(MaxWhiteSum - c);
                Dev.WriteWhite(c, w);
                if (RgbAnimates)
                    Dev.Send(ZoneRgb, (byte)RgbEffect.Static, Mix(R0, R1, e), Mix(G0, G1, e), Mix(B0, B1, e));
            }
        }

        FadePlan BeginFade(LightState from, LightState target)
        {
            FadePlan p = new FadePlan { Dev = this, From = from, To = target };
            // цвет RGB на старте и в конце перехода (эффекты без цвета считаем чёрными)
            if (HasColor(from.Effect)) { p.R0 = from.R; p.G0 = from.G; p.B0 = from.B; }
            if (HasColor(target.Effect)) { p.R1 = target.R; p.G1 = target.G; p.B1 = target.B; }
            bool sameEffect = from.Effect == target.Effect && p.R0 == p.R1 && p.G0 == p.G1 && p.B0 == p.B1;
            p.RgbAnimates = !sameEffect && (p.R0 + p.G0 + p.B0 + p.R1 + p.G1 + p.B1) > 0;

            // анимированный эффект на старте «замораживаем» в статичный цвет, иначе он мешает переходу
            if (!sameEffect && from.Effect != RgbEffect.Static && from.Effect != RgbEffect.Off)
            {
                WriteWhite(from.Cold, from.Warm);
                SendRgb(RgbEffect.Static, p.R0, p.G0, p.B0);
            }
            return p;
        }

        public void FadeOut(int durationMs)
        {
            LightState dark = new LightState { Effect = RgbEffect.Off };
            FadeTo(dark, durationMs);
        }
    }
}
