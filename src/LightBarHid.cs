// Доступ к HID-устройству через системные hid.dll, setupapi.dll и kernel32.dll — без DLL производителя.
// Работает и в 32-битном, и в 64-битном процессе. C# 5.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LightBar
{
    /// <summary>Язык сообщений об ошибках ядра и HID. По умолчанию русский (так пишет lightbar.ps1);
    /// приложение переключает его вместе с языком интерфейса.</summary>
    public static class Msg
    {
        public static volatile bool English;
        public static string T(string ru, string en) { return English ? en : ru; }
    }

    public sealed class HidDevice : IDisposable
    {
        // ---------------- WinAPI ----------------
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID, ProductID, VersionNumber;
        }

        const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
        const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
        const int ERROR_IO_PENDING = 997;
        const uint WAIT_OBJECT_0 = 0;
        const int HIDP_STATUS_SUCCESS = 0x00110000;

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pd);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pd);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pd, byte[] caps);   // HIDP_CAPS, 64 байта
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_FlushQueue(SafeFileHandle h);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetSerialNumberString(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetManufacturerString(SafeFileHandle h, byte[] buf, int len);

        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int toRead, IntPtr read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int transferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIo(SafeFileHandle h);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);

        // ---------------- экземпляр ----------------
        readonly SafeFileHandle handle;
        public readonly string Path;
        public readonly int InputLength, OutputLength;
        public readonly ushort UsagePage, Usage;

        HidDevice(string path, SafeFileHandle h, int inLen, int outLen, ushort usagePage, ushort usage)
        {
            Path = path; handle = h; InputLength = inLen; OutputLength = outLen; UsagePage = usagePage; Usage = usage;
        }

        static Exception Win32(string what)
        {
            int e = Marshal.GetLastWin32Error();
            return new LightBarException(what + ": " + new Win32Exception(e).Message, e);
        }

        /// <summary>Пути всех HID-интерфейсов с данными VID/PID (по пути, без открытия устройства).</summary>
        public static List<string> FindPaths(ushort vid, ushort pid)
        {
            List<string> res = new List<string>();
            string tag = string.Format("vid_{0:x4}&pid_{1:x4}", vid, pid);
            Guid g;
            HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) throw Win32("SetupDiGetClassDevs");
            try
            {
                for (int i = 0; ; i++)
                {
                    SP_DEVICE_INTERFACE_DATA d = new SP_DEVICE_INTERFACE_DATA();
                    d.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                    int need;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(need);
                    try
                    {
                        // SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize = 8 в x64, 6 в x86
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref d, detail, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(detail + 4);
                        if (path != null && path.ToLowerInvariant().Contains(tag)) res.Add(path);
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        public static HidDevice Open(string path)
        {
            SafeFileHandle h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid) throw Win32(Msg.T("Не удалось открыть устройство", "Could not open the device"));
            try
            {
                IntPtr pd;
                if (!HidD_GetPreparsedData(h, out pd)) throw Win32("HidD_GetPreparsedData");
                byte[] caps = new byte[64];
                int st;
                try { st = HidP_GetCaps(pd, caps); }
                finally { HidD_FreePreparsedData(pd); }
                if (st != HIDP_STATUS_SUCCESS) throw new LightBarException("HidP_GetCaps", st);
                return new HidDevice(path, h,
                    BitConverter.ToUInt16(caps, 4), BitConverter.ToUInt16(caps, 6),
                    BitConverter.ToUInt16(caps, 2), BitConverter.ToUInt16(caps, 0));
            }
            catch { h.Dispose(); throw; }
        }

        public string GetSerial() { return GetString(HidD_GetSerialNumberString); }
        public string GetProduct() { return GetString(HidD_GetProductString); }
        public string GetManufacturer() { return GetString(HidD_GetManufacturerString); }

        delegate bool StringGetter(SafeFileHandle h, byte[] buf, int len);
        string GetString(StringGetter f)
        {
            byte[] b = new byte[512];
            if (!f(handle, b, b.Length)) return "";
            string s = Encoding.Unicode.GetString(b);
            int z = s.IndexOf('\0');
            return z >= 0 ? s.Substring(0, z) : s;
        }

        /// <summary>Выходной отчёт через управляющий канал (HidD_SetOutputReport). Первый байт — Report ID.</summary>
        public void SetOutputReport(byte[] report)
        {
            if (!HidD_SetOutputReport(handle, report, report.Length)) throw Win32(Msg.T("Запись в лампу", "Write to lamp"));
        }

        public void FlushQueue()
        {
            if (!HidD_FlushQueue(handle)) throw Win32("HidD_FlushQueue");
        }

        /// <summary>Входной отчёт; null, если за timeoutMs ничего не пришло.</summary>
        public byte[] ReadReport(int timeoutMs)
        {
            int len = InputLength;
            IntPtr buf = Marshal.AllocHGlobal(len);
            IntPtr ov = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
            using (ManualResetEvent ev = new ManualResetEvent(false))
            {
                try
                {
                    NativeOverlapped o = new NativeOverlapped();
                    o.EventHandle = ev.SafeWaitHandle.DangerousGetHandle();
                    Marshal.StructureToPtr(o, ov, false);
                    int got;
                    if (!ReadFile(handle, buf, len, IntPtr.Zero, ov))
                    {
                        if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) throw Win32(Msg.T("Чтение из лампы", "Read from lamp"));
                        if (WaitForSingleObject(o.EventHandle, (uint)Math.Max(0, timeoutMs)) != WAIT_OBJECT_0)
                        {
                            CancelIo(handle);
                            GetOverlappedResult(handle, ov, out got, true);   // дождаться отмены, прежде чем освободить буфер
                            return null;
                        }
                    }
                    if (!GetOverlappedResult(handle, ov, out got, true)) throw Win32(Msg.T("Чтение из лампы", "Read from lamp"));
                    byte[] res = new byte[got];
                    Marshal.Copy(buf, res, 0, got);
                    return res;
                }
                finally
                {
                    Marshal.FreeHGlobal(ov);
                    Marshal.FreeHGlobal(buf);
                }
            }
        }

        public void Dispose() { handle.Dispose(); }
    }
}
