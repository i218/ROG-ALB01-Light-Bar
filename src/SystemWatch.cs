// Системные события для автоматики ламп: блокировка, смена сеанса, сон, выключение и перезагрузка ПК.
// Скрытое окно верхнего уровня (NativeWindow без родителя) получает WM_QUERYENDSESSION, как и окно
// программы, поэтому автоматика одинаково работает в отдельном окне LightBar и внутри хаба. C# 5.
using System;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LightBar
{
    public sealed class SystemWatch : NativeWindow, IDisposable
    {
        const int WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
        const long ENDSESSION_LOGOFF = 0x80000000;

        readonly LampController lamp;
        readonly SynchronizationContext ui;
        bool disposed;

        /// <summary>Создавать в потоке окна: события передаются контроллеру в этом потоке.</summary>
        public SystemWatch(LampController lamp)
        {
            this.lamp = lamp;
            ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
            CreateHandle(new CreateParams { Caption = "LightBar.SystemWatch" });
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        /// <summary>Завершение работы и перезагрузка. WM_QUERYENDSESSION приходит всем окнам верхнего
        /// уровня, и скрытым тоже, в их потоке, поэтому лампы гасятся прямо здесь, до ответа Windows.
        /// Принудительное завершение (shutdown /f) WM_QUERYENDSESSION не шлёт, тогда гасим по WM_ENDSESSION.
        /// Выход из учётной записи (ENDSESSION_LOGOFF) лампу не гасит.</summary>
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

        void Post(Action a)
        {
            if (disposed) return;
            ui.Post(delegate { if (!disposed) a(); }, null);
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) Post(lamp.OnSessionLock);
            else if (e.Reason == SessionSwitchReason.SessionUnlock) Post(lamp.OnSessionUnlock);
            else Post(lamp.CheckSession);   // смена пользователя, удалённый вход
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            // Suspend — синхронно: после возврата из обработчика система может уснуть
            if (e.Mode == PowerModes.Suspend)
            {
                if (!disposed) ui.Send(delegate { if (!disposed) lamp.OnSuspend(); }, null);
            }
            else if (e.Mode == PowerModes.Resume) Post(lamp.OnResume);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            DestroyHandle();
        }
    }
}
