using System;
using System.Diagnostics;
using System.Threading;

namespace FanAggressor {
    public sealed class Guard : IDisposable {
        readonly EventWaitHandle active, beat, expired, ready, recover;
        readonly Process child;
        public Guard() {
            string id = "Local\\FanAggressor-" + Guid.NewGuid().ToString("N");
            active = new EventWaitHandle(false, EventResetMode.ManualReset, id + "-active");
            beat = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-beat");
            expired = new EventWaitHandle(false, EventResetMode.ManualReset, id + "-expired");
            ready = new EventWaitHandle(false, EventResetMode.ManualReset, id + "-ready");
            recover = new EventWaitHandle(false, EventResetMode.ManualReset, id + "-recover");
            child = Process.Start(new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath, "--guard " + Process.GetCurrentProcess().Id + " " + id) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
            if (!ready.WaitOne(5000)) throw new InvalidOperationException("O processo de recuperação não iniciou.");
        }
        public void Pulse() { beat.Set(); }
        public bool Healthy { get { return !recover.WaitOne(0) && !expired.WaitOne(0) && !child.HasExited; } }
        public bool Finished { get { return child.HasExited; } }
        public bool Restored { get { return child.HasExited && child.ExitCode == 0 && expired.WaitOne(0); } }
        public void RequestRecovery() { recover.Set(); }
        public void Acquire() {
            if (!Healthy) throw new InvalidOperationException("Recuperação de segurança ativada.");
            active.Set();
        }
        public void Release() { active.Reset(); }
        public void Dispose() { active.Dispose(); beat.Dispose(); expired.Dispose(); ready.Dispose(); recover.Dispose(); child.Dispose(); }
        public static int Run(int parentId, string id) {
            using (var active = EventWaitHandle.OpenExisting(id + "-active"))
            using (var beat = EventWaitHandle.OpenExisting(id + "-beat"))
            using (var expired = EventWaitHandle.OpenExisting(id + "-expired"))
            using (var ready = EventWaitHandle.OpenExisting(id + "-ready"))
            using (var recover = EventWaitHandle.OpenExisting(id + "-recover")) {
                ready.Set();
                Process parent;
                try { parent = Process.GetProcessById(parentId); } catch { parent = null; }
                var sinceBeat = Stopwatch.StartNew();
                using (parent) {
                    var signals = new WaitHandle[] { recover, beat };
                    while (parent != null && !parent.HasExited) {
                        int signal = WaitHandle.WaitAny(signals, 1000);
                        if (signal == 0) break;
                        if (signal == 1) sinceBeat.Restart();
                        if (active.WaitOne(0) && sinceBeat.ElapsedMilliseconds > 15000) break;
                    }
                }
                expired.Set();
                if (active.WaitOne(0)) {
                    using (var hw = new HardwareTransport()) {
                        for (int i = 0; i < 12 && active.WaitOne(0); i++) {
                            try { hw.Auto(); active.Reset(); return 0; }
                            catch (Exception e) { Program.Log("Recuperação: " + e.Message); }
                            Thread.Sleep(i < 4 ? 1000 : 3000);
                        }
                    }
                    if (active.WaitOne(0)) return 1;
                }
                return 0;
            }
        }
    }
}
