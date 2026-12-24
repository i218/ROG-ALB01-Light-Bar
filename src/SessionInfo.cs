// Чей сейчас компьютер. При быстрой смене пользователей программа может работать сразу в
// нескольких сеансах Windows, а устройство одно. Управляет им только копия из сеанса, который
// сейчас на консоли (за монитором и клавиатурой); копии в остальных сеансах молчат. C# 5.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LightBar
{
    public static class SessionInfo
    {
        [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();

        static readonly int mySession = Process.GetCurrentProcess().SessionId;

        public static int MySession { get { return mySession; } }

        /// <summary>Сеанс этой копии сейчас на консоли. Во время переключения консоль бывает ничьей —
        /// тогда false.</summary>
        public static bool IsActiveConsole
        {
            get
            {
                uint id = WTSGetActiveConsoleSessionId();
                return id != 0xFFFFFFFF && id == (uint)mySession;
            }
        }
    }
}
