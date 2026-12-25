// Кто ведёт лампы в этом сеансе Windows: отдельный LightBar или LightBar внутри хаба. Лампы ведёт
// тот, кто держит mutex Local\LightBar.Device. Остальные могут попросить его показать окно (Show)
// или отдать лампы (Release). Хаб может работать с правами администратора, а отдельный LightBar —
// без них, поэтому у объектов явный доступ для текущего пользователя. C# 5.
using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace LightBar
{
    public sealed class DeviceOwner : IDisposable
    {
        public const string MutexName = @"Local\LightBar.Device";
        public const string ShowEventName = @"Local\LightBar.Device.Show";
        public const string ReleaseEventName = @"Local\LightBar.Device.Release";

        /// <summary>Другая копия просит показать окно. Вызывается в потоке, где создан объект.</summary>
        public event Action ShowRequested;
        /// <summary>Другая копия просит отдать лампы.</summary>
        public event Action ReleaseRequested;

        readonly SynchronizationContext ui;
        Mutex mutex;
        bool owned, disposed;
        EventWaitHandle showEvent, releaseEvent;
        RegisteredWaitHandle showWait, releaseWait;

        /// <summary>Создавать в потоке окна: в нём же надо звать TryTake и Dispose (mutex принадлежит потоку).</summary>
        public DeviceOwner()
        {
            ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
        }

        public bool Owned { get { return owned; } }

        static SecurityIdentifier Me { get { return WindowsIdentity.GetCurrent().User; } }

        /// <summary>Занять лампы, если их никто не ведёт. true — теперь ведём мы.</summary>
        public bool TryTake()
        {
            if (owned) return true;
            if (mutex == null)
            {
                MutexSecurity ms = new MutexSecurity();
                ms.AddAccessRule(new MutexAccessRule(Me, MutexRights.FullControl, AccessControlType.Allow));
                bool created;
                try { mutex = new Mutex(false, MutexName, out created, ms); }
                catch (UnauthorizedAccessException) { return false; }   // объект есть, но открыть его нельзя — значит, занят
            }
            try { owned = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { owned = true; }   // прежний владелец завершился, не отпустив
            if (!owned) return false;

            showEvent = MakeEvent(ShowEventName);
            releaseEvent = MakeEvent(ReleaseEventName);
            showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, delegate { Post(ShowRequested); }, null, -1, false);
            releaseWait = ThreadPool.RegisterWaitForSingleObject(releaseEvent, delegate { Post(ReleaseRequested); }, null, -1, false);
            return true;
        }

        static EventWaitHandle MakeEvent(string name)
        {
            EventWaitHandleSecurity es = new EventWaitHandleSecurity();
            es.AddAccessRule(new EventWaitHandleAccessRule(Me, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool created;
            return new EventWaitHandle(false, EventResetMode.AutoReset, name, out created, es);
        }

        void Post(Action handler)
        {
            if (handler == null) return;
            ui.Post(delegate { if (!disposed) handler(); }, null);
        }

        /// <summary>Попросить того, кто ведёт лампы, показать окно. false — никто не ведёт.</summary>
        public static bool AskShow() { return Signal(ShowEventName); }

        /// <summary>Попросить того, кто ведёт лампы, отдать их и закрыться.</summary>
        public static bool AskRelease() { return Signal(ReleaseEventName); }

        static bool Signal(string name)
        {
            try { using (EventWaitHandle ev = EventWaitHandle.OpenExisting(name, EventWaitHandleRights.Modify)) return ev.Set(); }
            catch { return false; }
        }

        /// <summary>Отпустить лампы. Звать в том же потоке, где вызван TryTake.</summary>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (showWait != null) showWait.Unregister(null);
            if (releaseWait != null) releaseWait.Unregister(null);
            if (showEvent != null) showEvent.Dispose();
            if (releaseEvent != null) releaseEvent.Dispose();
            if (mutex != null)
            {
                if (owned) { try { mutex.ReleaseMutex(); } catch { } }
                mutex.Dispose();
            }
            owned = false;
        }
    }
}
