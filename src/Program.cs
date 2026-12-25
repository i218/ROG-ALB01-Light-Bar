// Точка входа отдельного LightBar: один экземпляр на сеанс, захват ламп, окно. C# 5.
using System;
using System.Threading;
using System.Windows.Forms;

namespace LightBar
{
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
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

                using (DeviceOwner owner = new DeviceOwner())
                {
                    // лампы уже ведёт хаб: показать его окно вместо второй копии
                    if (!owner.TryTake())
                    {
                        DeviceOwner.AskShow();
                        return;
                    }

                    AppSettings settings = AppSettings.Load();
                    MainForm form = new MainForm(settings, startInTray);
                    owner.ShowRequested += form.ShowMain;
                    owner.ReleaseRequested += form.ExitApp;   // хаб забирает лампы: закрыться, свет остаётся как есть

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
}
