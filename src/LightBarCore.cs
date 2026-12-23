// Ядро управления ROG Aura Monitor Light Bar (ALB01, USB 0B05:1AC8).
// Работает через ScreenLightBarHid.dll (32-битная, из DisplayWidget Center), которая
// должна лежать рядом с exe или быть заранее загружена через LoadLibrary.
// Процесс обязан быть 32-битным (x86).
// Написано под C# 5 (csc из .NET Framework 4).
using System;
using System.Runtime.InteropServices;

namespace LightBar
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    public struct DeviceInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DevicePath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProductName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ModelName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Manufacturer;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string SerialNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string BootloaderVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string FirmwareVersion;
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
            : base(string.Format("{0}: код ошибки {1}", what, code)) { Code = code; }
        public LightBarException(string message) : base(message) { Code = -1; }
    }

    internal static class Native
    {
        const string Dll = "ScreenLightBarHid.dll";
        const CallingConvention CC = CallingConvention.Cdecl;

        [DllImport(Dll, CallingConvention = CC)] public static extern int SLB_EnumDevices(IntPtr[] deviceArray, int vendorId, int productId, ref int deviceNum);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_SetCtLight(string sn, byte ct6500K, byte ct2700K);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_GetCtLight(string sn, out byte ct6500K, out byte ct2700K);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_GetRgbLight(string sn, out byte r, out byte g, out byte b);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_GetRgbEffectID(string sn, out byte effectId);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_GetOverPowerState(string sn, out byte overPower);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_SetRgbEffectStatic(string sn, byte r, byte g, byte b);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_SetRgbEffectBreath(string sn, byte r, byte g, byte b);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_SetRgbEffectStrobe(string sn, byte r, byte g, byte b);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_SetRgbEffectCycle(string sn);
        [DllImport(Dll, CallingConvention = CC, CharSet = CharSet.Unicode)] public static extern int SLB_SetRgbEffectRainbow(string sn);
    }

    public class LightBarDevice
    {
        public const int VendorId = 0x0B05;
        public const int ProductId = 0x1AC8;
        public const double PowerLimit = 0.7;                 // DisplayWidget Center даёт белому не больше 70%
        public const int MaxWhiteSum = 178;                   // floor(0.7 * 255)
        public const int MinKelvin = 2700, MaxKelvin = 6500;

        static readonly object Sync = new object();

        public readonly DeviceInfo Info;
        public string Serial { get { return Info.SerialNumber; } }

        LightBarDevice(DeviceInfo info) { Info = info; }

        // ---------- поиск ----------
        public static DeviceInfo[] Enumerate()
        {
            lock (Sync)
            {
                int n = 0;
                Native.SLB_EnumDevices(null, VendorId, ProductId, ref n);
                if (n <= 0) return new DeviceInfo[0];
                int size = Marshal.SizeOf(typeof(DeviceInfo));
                IntPtr[] buf = new IntPtr[n];
                try
                {
                    for (int i = 0; i < n; i++) buf[i] = Marshal.AllocHGlobal(size);
                    Native.SLB_EnumDevices(buf, VendorId, ProductId, ref n);
                    DeviceInfo[] res = new DeviceInfo[Math.Min(n, buf.Length)];
                    for (int i = 0; i < res.Length; i++) res[i] = (DeviceInfo)Marshal.PtrToStructure(buf[i], typeof(DeviceInfo));
                    return res;
                }
                finally
                {
                    foreach (IntPtr p in buf) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
                }
            }
        }

        /// <summary>Первая лампа (или с заданным серийным номером); null, если не найдена.</summary>
        public static LightBarDevice Find(string serial)
        {
            foreach (DeviceInfo d in Enumerate())
                if (string.IsNullOrEmpty(serial) || string.Equals(d.SerialNumber, serial, StringComparison.OrdinalIgnoreCase))
                    return new LightBarDevice(d);
            return null;
        }

        static void Check(string what, int rc)
        {
            if (rc != 0) throw new LightBarException(what, rc);
        }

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
            lock (Sync)
            {
                LightState s = new LightState();
                byte e;
                Check("GetCtLight", Native.SLB_GetCtLight(Serial, out s.Cold, out s.Warm));
                Check("GetRgbLight", Native.SLB_GetRgbLight(Serial, out s.R, out s.G, out s.B));
                Check("GetRgbEffectID", Native.SLB_GetRgbEffectID(Serial, out e));
                s.Effect = (RgbEffect)e;
                return s;
            }
        }

        public bool IsOverPower()
        {
            lock (Sync)
            {
                byte o;
                Check("GetOverPowerState", Native.SLB_GetOverPowerState(Serial, out o));
                return o != 0;
            }
        }

        // ---------- запись ----------
        public void SetWhiteChannels(byte cold, byte warm)
        {
            if (cold + warm > MaxWhiteSum)
                throw new LightBarException(string.Format("Сумма каналов {0} больше лимита {1}", cold + warm, MaxWhiteSum));
            lock (Sync) Check("SetCtLight", Native.SLB_SetCtLight(Serial, cold, warm));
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
            lock (Sync)
            {
                byte c, w;
                Check("GetCtLight", Native.SLB_GetCtLight(Serial, out c, out w));
                Check("SetCtLight", Native.SLB_SetCtLight(Serial, c, w));
                SendRgb(effect, r, g, b);
            }
        }

        void SendRgb(RgbEffect effect, byte r, byte g, byte b)
        {
            switch (effect)
            {
                case RgbEffect.Static: Check("SetRgbEffectStatic", Native.SLB_SetRgbEffectStatic(Serial, r, g, b)); break;
                case RgbEffect.Breath: Check("SetRgbEffectBreath", Native.SLB_SetRgbEffectBreath(Serial, r, g, b)); break;
                case RgbEffect.Strobe: Check("SetRgbEffectStrobe", Native.SLB_SetRgbEffectStrobe(Serial, r, g, b)); break;
                case RgbEffect.Cycle: Check("SetRgbEffectCycle", Native.SLB_SetRgbEffectCycle(Serial)); break;
                case RgbEffect.Rainbow: Check("SetRgbEffectRainbow", Native.SLB_SetRgbEffectRainbow(Serial)); break;
                default: Check("SetRgbEffectStatic", Native.SLB_SetRgbEffectStatic(Serial, 0, 0, 0)); break; // Off: как «Dark» в DWC
            }
        }

        /// <summary>Белый, затем RGB — в правильном порядке.</summary>
        public void Apply(LightState s)
        {
            lock (Sync)
            {
                if (s.Cold + s.Warm > MaxWhiteSum) throw new LightBarException("Сумма белых каналов больше лимита");
                Check("SetCtLight", Native.SLB_SetCtLight(Serial, s.Cold, s.Warm));
                SendRgb(s.Effect, s.R, s.G, s.B);
            }
        }

        public void TurnOff()
        {
            lock (Sync)
            {
                Check("SetCtLight", Native.SLB_SetCtLight(Serial, 0, 0));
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
            lock (Sync) FadeTo(GetState(), target, durationMs);
        }

        /// <summary>
        /// Плавный переход from → target за durationMs. Белый и статичный цвет RGB меняются по шагам;
        /// анимированные эффекты на время перехода замирают (или выключаются), а целевой эффект
        /// включается в конце. Каждый шаг: сначала белый, потом RGB.
        /// </summary>
        public void FadeTo(LightState from, LightState target, int durationMs)
        {
            if (target.Cold + target.Warm > MaxWhiteSum) throw new LightBarException("Сумма белых каналов больше лимита");
            lock (Sync)
            {
                if (durationMs <= 0 || from == null) { Apply(target); return; }

                // цвет RGB на старте и в конце перехода (эффекты без цвета считаем чёрными)
                byte r0 = 0, g0 = 0, b0 = 0, r1 = 0, g1 = 0, b1 = 0;
                if (HasColor(from.Effect)) { r0 = from.R; g0 = from.G; b0 = from.B; }
                if (HasColor(target.Effect)) { r1 = target.R; g1 = target.G; b1 = target.B; }
                bool sameEffect = from.Effect == target.Effect && r0 == r1 && g0 == g1 && b0 == b1;
                bool rgbAnimates = !sameEffect && (r0 + g0 + b0 + r1 + g1 + b1) > 0;

                // анимированный эффект на старте «замораживаем» в статичный цвет, иначе он мешает переходу
                if (!sameEffect && from.Effect != RgbEffect.Static && from.Effect != RgbEffect.Off)
                {
                    Check("SetCtLight", Native.SLB_SetCtLight(Serial, from.Cold, from.Warm));
                    SendRgb(RgbEffect.Static, r0, g0, b0);
                }

                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / durationMs);
                    double e = t * t * (3 - 2 * t);   // smoothstep: мягкий старт и финиш
                    byte c = Mix(from.Cold, target.Cold, e), w = Mix(from.Warm, target.Warm, e);
                    if (c + w > MaxWhiteSum) w = (byte)(MaxWhiteSum - c);
                    Check("SetCtLight", Native.SLB_SetCtLight(Serial, c, w));
                    if (rgbAnimates)
                        Check("SetRgbEffectStatic", Native.SLB_SetRgbEffectStatic(Serial, Mix(r0, r1, e), Mix(g0, g1, e), Mix(b0, b1, e)));
                    if (t >= 1.0) break;
                    System.Threading.Thread.Sleep(StepMs);
                }

                // финальное состояние точно, включая целевой эффект
                Apply(target);
            }
        }

        public void FadeOut(int durationMs)
        {
            LightState dark = new LightState { Effect = RgbEffect.Off };
            FadeTo(dark, durationMs);
        }
    }
}
