using System;
using System.Threading;
using System.Windows.Forms;

namespace SteamToolbox.App
{
    /// <summary>
    /// 单实例：用 Local\ 命名互斥量（Global\ 需要 SeCreateGlobalPrivilege，
    /// 普通用户持有时可能失败，故不使用）。
    /// </summary>
    public sealed class SingleInstanceGuard : IDisposable
    {
        private const string MutexName = @"Local\SteamToolbox.SingleInstance";
        private readonly Mutex _mutex;
        private readonly bool _owned;

        private SingleInstanceGuard(Mutex mutex, bool owned)
        {
            _mutex = mutex;
            _owned = owned;
        }

        public static SingleInstanceGuard Acquire()
        {
            bool created;
            var m = new Mutex(true, MutexName, out created);
            if (!created)
            {
                m.Dispose();
                return null;
            }
            return new SingleInstanceGuard(m, true);
        }

        public void Dispose()
        {
            try
            {
                if (_owned) _mutex.ReleaseMutex();
            }
            catch (Exception) { }
            try { _mutex.Dispose(); } catch (Exception) { }
        }
    }
}
