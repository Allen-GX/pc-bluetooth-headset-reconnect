using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("耳机自连")]
[assembly: AssemblyProduct("耳机自连")]
[assembly: AssemblyDescription("HUAWEI FreeClip 2 后台重连")]
[assembly: AssemblyVersion("2.4.0.0")]

namespace FreeClip
{
    static class Program
    {
        const string Instance = @"Local\FreeClip2.Reconnect.Tray";
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [STAThread]
        static void Main(string[] args)
        {
            bool first, manual = Array.IndexOf(args, "--connect") >= 0;
            using (var singleton = new Mutex(false, Instance, out first))
            using (var request = new EventWaitHandle(false, EventResetMode.AutoReset, Instance + ".Connect"))
            {
                if (manual) request.Set();
                if (!first) return;
                try
                {
                    SetProcessDpiAwarenessContext(new IntPtr(-4));
                    Application.EnableVisualStyles();
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    using (var tray = new Tray(request)) Application.Run(tray);
                }
                catch (Exception ex) { Log.Write("运行异常 " + ex); }
            }
        }
    }

    sealed class Tray : ApplicationContext
    {
        const string Name = "HUAWEI FreeClip 2";
        readonly NotifyIcon icon = new NotifyIcon();
        readonly Icon normal = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        readonly Icon ready, paused, waiting;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem enable, periodic, startup, manual, pause, status, release;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 40 };
        readonly Audio.PeakWatch peaks = new Audio.PeakWatch();
        readonly EventWaitHandle request;
        readonly Config cfg = Config.Load();
        Headset headset;
        long nextDiscovery;
        readonly Scheduler schedule;
        Handoff handoff = new Handoff();
        readonly Changes monitor = new Changes();
        readonly DisplayWatch display;
        Task<Snapshot> task;
        CancellationTokenSource cancel;
        bool sending, yielding, disposed, waitingForSound, sampleError;
        long nextSample, confirmRelease, consumedPeak = -1, detectedAt, sentAt;
        bool demandDuringRelease;
        volatile bool suspended, displayOff;
        bool awayTask, awayVerify;
        long nextAway, releaseNotBefore;
        string lastAway;
        int refreshSession, resume, refreshMonitor;
        long checkSession, nextMonitor, lastTick, eventAfter;
        string detail = "正在检测";
        string lastMessage;
        long showErrorUntil;
        static long Now { get { return Session.GetTickCount64(); } }
        bool Paused { get { return cfg.PauseUntilUtc > DateTime.UtcNow.Ticks; } }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
        Icon Mark(Color color)
        {
            using (var bitmap = new Bitmap(32,32))
            using (var g = Graphics.FromImage(bitmap))
            using (var fill = new SolidBrush(color))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawIcon(normal, new Rectangle(0,0,32,32));
                g.FillEllipse(Brushes.White, 18,18,14,14);
                g.FillEllipse(fill, 20,20,10,10);
                IntPtr handle = bitmap.GetHicon();
                try { using (var temp = Icon.FromHandle(handle)) return (Icon)temp.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        ToolStripMenuItem Item(string text, Action action)
        {
            var item = new ToolStripMenuItem(text);
            if (action != null) item.Click += delegate { action(); };
            else item.Enabled = false;
            menu.Items.Add(item);
            return item;
        }

        public Tray(EventWaitHandle connect)
        {
            request = connect;
            schedule = new Scheduler(cfg.Enabled && !Paused, cfg.PeriodicCheck, Now);
            ready = Mark(Color.FromArgb(0,170,95));
            paused = Mark(Color.DimGray);
            waiting = Mark(Color.DarkOrange);
            Item(Name, null);
            status = Item("", null);
            menu.Items.Add(new ToolStripSeparator());
            manual = Item("立即连接一次", Connect);
            enable = Item("启用自动连接", delegate {
                cfg.Enabled = !cfg.Enabled;
                cfg.PauseUntilUtc = 0;
                Apply();
            });
            release = Item("静音占用时自动让给手机", delegate {
                cfg.ReleaseOnSilence = !cfg.ReleaseOnSilence;
                Apply();
            });
            pause = Item("暂停 1 小时", delegate {
                cfg.PauseUntilUtc = Paused ? 0 : DateTime.UtcNow.AddHours(1).Ticks;
                Apply();
            });
            periodic = Item("每 20 分钟检查", delegate {
                cfg.PeriodicCheck = !cfg.PeriodicCheck;
                schedule.SetPeriodic(cfg.PeriodicCheck, Now);
                Save();
            });
            startup = Item("开机自启动", delegate {
                try { Startup.Set(!Startup.Exists); }
                catch (Exception ex) { Error("自启动设置失败", ex); }
                cfg.AutoStart = Startup.Exists;
                Save();
            });
            menu.Items.Add(new ToolStripSeparator());
            Item("查看日志", delegate {
                try { Process.Start("notepad.exe", "\"" + Log.FileName + "\""); }
                catch (Exception ex) { Error("无法打开日志", ex); }
            });
            Item("退出", ExitThread);
            menu.Opening += delegate { UpdateMenu(); };
            icon.ContextMenuStrip = menu;
            icon.MouseDoubleClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Connect(); };
            Log.Write("耳机自连 2.4 启动 PID=" + Process.GetCurrentProcess().Id + " 自动=" + cfg.Enabled + " 静音让出=" + cfg.ReleaseOnSilence);
            if (cfg.AutoStart)
            {
                try { Startup.Set(true); }
                catch (Exception ex) { Error("启动项迁移失败", ex); }
            }
            Save();
            UpdateMenu();
            icon.Visible = true;
            SystemEvents.SessionSwitch += Switched;
            SystemEvents.PowerModeChanged += PowerChanged;
            try
            {
                display = new DisplayWatch(DisplayChanged);
                Log.Write("已注册息屏和亮屏通知");
            }
            catch (Exception ex) { Log.Write("息屏通知注册失败，保留锁屏监听 " + ex.Message); }
            timer.Tick += Tick;
            timer.Start();
        }

        void Error(string info, Exception ex)
        {
            Log.Write(info + " " + ex.Message);
            showErrorUntil = Now + 15000;
            status.Text = info;
        }

        void Save()
        {
            try { cfg.Save(); }
            catch (Exception ex) { Error("设置未保存", ex); }
            UpdateMenu();
        }

        void Apply()
        {
            Abort();
            schedule.Enabled = cfg.Enabled && !Paused;
            if (schedule.Enabled) schedule.Trigger(Reason.Enable, Now);
            Log.Write("自动=" + cfg.Enabled + " 暂停=" + Paused);
            Save();
        }

        void Abort()
        {
            if (cancel != null) cancel.Cancel();
            schedule.Cancel();
            handoff = new Handoff();
            peaks.Enable(false);
            consumedPeak = Now;
            nextSample = 0;
            detectedAt = sentAt = 0;
            demandDuringRelease = false;
            waitingForSound = false;
            confirmRelease = 0;
            nextAway = releaseNotBefore = 0;
            lastAway = null;
        }

        void UpdateMenu()
        {
            enable.Checked = cfg.Enabled;
            release.Enabled = schedule.Enabled;
            release.Checked = cfg.ReleaseOnSilence;
            pause.Enabled = cfg.Enabled;
            pause.Text = Paused ? "恢复自动连接" : "暂停 1 小时";
            periodic.Checked = cfg.PeriodicCheck;
            periodic.Enabled = schedule.Enabled;
            startup.Checked = Startup.Exists;
            bool busy = sending || schedule.VerifyUntil != 0 || schedule.Pending == Reason.Manual;
            manual.Enabled = !schedule.Locked && !busy && !yielding;
            string state = busy ? "正在连接" : detail;
            if (waitingForSound && schedule.Enabled && !busy && schedule.Current == State.Offline && !detail.StartsWith("蓝牙已连接"))
                state = "等待电脑播放";
            if (schedule.Pending == Reason.Retry)
                state += " · " + DateTime.Now.AddMilliseconds(Math.Max(0, schedule.Due - Now)).ToString("HH:mm:ss") + " 重试";
            if (Paused) state += " · 暂停至 " + new DateTime(cfg.PauseUntilUtc, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm");
            else if (!cfg.Enabled) state += " · 自动连接已关";
            if (showErrorUntil <= Now) status.Text = state;
            string tip = "耳机自连\n" + Name + "\n" + status.Text;
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            var next = !schedule.Enabled ? paused : busy ? waiting : schedule.Current == State.Ready ? ready : normal;
            if (icon.Icon != next) icon.Icon = next;
        }

        void Connect()
        {
            if (sending || yielding || schedule.Locked || schedule.VerifyUntil != 0) return;
            if (headset == null && !Discover(Now)) return;
            handoff.Manual(Now);
            waitingForSound = false;
            schedule.Trigger(Reason.Manual, Now);
            UpdateMenu();
        }

        bool Discover(long now)
        {
            nextDiscovery = now + 10000;
            string previous = detail;
            try { headset = Pairing.Discover(out detail); }
            catch (Exception) { detail = "配对信息暂不可用"; }
            if (previous != detail) Log.Write(detail);
            UpdateMenu();
            return headset != null;
        }

        void Switched(object sender, SessionSwitchEventArgs args)
        {
            Interlocked.Exchange(ref refreshSession, 1);
            if (args.Reason == SessionSwitchReason.SessionUnlock)
                Interlocked.Exchange(ref resume, 2);
        }

        void DisplayChanged(bool off)
        {
            if (displayOff == off) return;
            displayOff = off;
            // Power notifications run on the tray thread. Stop an in-flight
            // reconnect immediately, even before the next timer tick.
            if (off && !awayTask && cancel != null) cancel.Cancel();
            Log.Write(off ? "屏幕已熄灭" : "屏幕已点亮");
            Interlocked.Exchange(ref refreshSession, 1);
        }

        bool StillAway()
        {
            return !suspended && (displayOff || Session.Locked());
        }

        void WhileAway(long now)
        {
            if (!schedule.Enabled || suspended || task != null) return;
            // Poll sparingly in case the driver reconnects without a device notification.
            bool changed = now >= releaseNotBefore && monitor.Pending;
            if (now < nextAway && !changed) return;
            awayTask = true;
            bool verify = awayVerify = now < releaseNotBefore;
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            task = Task.Run(() => headset.ReleaseAway(token, StillAway, verify), token);
        }

        void AwayComplete(Snapshot result, long now)
        {
            string message;
            if (result.Error != null)
            {
                releaseNotBefore = nextAway = now + 15000;
                message = result.Error;
            }
            else if (result.Yielded)
            {
                releaseNotBefore = now + 10000;
                nextAway = now + 1500;
                message = "已请求释放电脑侧耳机音频";
            }
            else if (result.Skipped)
            {
                nextAway = now + 2000;
                message = "麦克风或通话正在使用，暂缓释放";
            }
            else if (result.ActiveProfiles && result.Link == true)
            {
                nextAway = awayVerify ? releaseNotBefore : now + 3000;
                message = "音频端仍在连接，稍后复查";
            }
            else
            {
                nextAway = now + 15000;
                message = result.Link == null ? "蓝牙状态暂不可用" :
                    result.Link == false ? "电脑蓝牙连接已断开" : "电脑侧播放及通话端均未占用";
            }
            if (message != lastAway) Log.Write("离开电脑：" + message);
            lastAway = message;
        }

        void PowerChanged(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode == PowerModes.Suspend)
            {
                suspended = true;
                Interlocked.Exchange(ref refreshSession, 1);
            }
            if (args.Mode != PowerModes.Resume) return;
            suspended = false;
            Interlocked.Exchange(ref refreshSession, 1);
            Interlocked.CompareExchange(ref resume, 1, 0);
            Interlocked.Exchange(ref refreshMonitor, 1);
        }

        void Listen(long now)
        {
            if (Interlocked.Exchange(ref refreshMonitor, 0) != 0) nextMonitor = 0;
            if (now < nextMonitor) return;
            nextMonitor = now + Scheduler.Period;
            try
            {
                monitor.Dispose();
                monitor.Start();
                Log.Write("已注册音频设备事件");
            }
            catch (Exception ex)
            {
                nextMonitor = now + 60000;
                Log.Write("设备监听暂不可用，保留定时状态读取 " + ex.Message);
            }
        }

        void Tick(object sender, EventArgs e)
        {
            long now = Now;
            int wake = Interlocked.Exchange(ref resume, 0);
            if (now - lastTick > 15000 && lastTick != 0 && wake == 0) wake = 1;
            lastTick = now;
            if (Interlocked.Exchange(ref refreshSession, 0) != 0 || now >= checkSession || wake != 0)
            {
                checkSession = now + 5000;
                bool locked = true;
                try { locked = suspended || displayOff || !Session.Unlocked(); }
                catch (Exception ex) { if (!schedule.Locked) Log.Write("会话暂不可用 " + ex.Message); }
                // A delayed power notification must not replace an unlock with a passive resume check.
                if (locked != schedule.Locked || (wake != 0 && !locked && schedule.Pending != Reason.Unlock))
                {
                    Abort();
                    bool wasLocked = schedule.Locked;
                    schedule.SetLocked(locked, now);
                    if (!locked && !wasLocked) schedule.Trigger(wake == 2 ? Reason.Unlock : Reason.Resume, now);
                    Log.Write(locked ? "锁屏、息屏或挂起，暂停重连" : !schedule.Enabled ? "会话恢复，自动连接已暂停" :
                        schedule.Pending == Reason.Unlock ? "桌面已恢复，1 秒后检查并按需连接" : "会话恢复，5 秒后检查");
                }
            }
            peaks.Enable(headset != null && schedule.Enabled && !schedule.Locked && !suspended);
            if (task != null && task.IsCompleted) Complete(now);
            if (suspended) return;
            if (cfg.PauseUntilUtc != 0 && !Paused)
            {
                cfg.PauseUntilUtc = 0;
                Apply();
            }
            Listen(now);
            bool requested = !schedule.Locked && request.WaitOne(0);
            if (headset == null && !requested)
            {
                if (!schedule.Enabled || now < nextDiscovery || !Discover(now)) return;
            }
            if (schedule.Locked)
            {
                WhileAway(now);
                return;
            }
            if (requested) Connect();
            if (headset == null) return;
            schedule.Activity(now, Session.Idle);
            if (now >= eventAfter && monitor.Pending)
            {
                peaks.Invalidate();
                eventAfter = now + 150;
                schedule.NextRead = now;
            }
            if (task != null) return;
            long pulse = peaks.LastPeak;
            if (schedule.Enabled && pulse > consumedPeak && now - pulse <= 1300)
            {
                consumedPeak = pulse;
                bool ready = schedule.Current == State.Ready;
                ObservePlayback(new Usage { Sound = true, Target = ready }, now, pulse);
            }
            bool recent = handoff.Recent(now);
            Work work = schedule.Next(now, recent);
            bool allowSilent = schedule.AllowSilent;
            bool repair = schedule.Pending == Reason.Repair;
            bool sample = schedule.Enabled && now >= nextSample;
            if (work == Work.None && !sample) return;
            sending = work == Work.Connect;
            yielding = work == Work.None && cfg.ReleaseOnSilence && handoff.Yield &&
                !allowSilent && schedule.VerifyUntil == 0;
            if (sending)
            {
                if (schedule.Pending != Reason.Playback) detectedAt = now;
                Log.Write("检查 " + schedule.Pending);
            }
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            if (yielding) task = Task.Run(() => headset.Yield(token), token);
            else if (work == Work.None)
            {
                nextSample = now + (schedule.Current == State.Ready ? 650 : 400);
                bool offline = schedule.Current == State.Offline && schedule.VerifyUntil == 0;
                task = Task.Run(() => headset.Sample(token, offline), token);
            }
            else task = Task.Run(() => headset.Check(work == Work.Connect, token, allowSilent, recent, repair), token);
        }

        void ObservePlayback(Usage usage, long now, long onset)
        {
            handoff.Observe(usage, now);
            if (confirmRelease != 0 && usage != null && (usage.Sound || usage.Call))
                demandDuringRelease = true;
            if (handoff.Start && schedule.VerifyUntil == 0)
            {
                waitingForSound = false;
                detectedAt = onset;
                schedule.Trigger(Reason.Playback, now);
            }
            if (!handoff.Demand && schedule.Pending == Reason.Retry)
            {
                schedule.Cancel();
                UpdateMenu();
            }
        }

        void Complete(long now)
        {
            bool wasAway = awayTask;
            awayTask = false;
            bool wasSending = sending;
            bool wasYielding = yielding;
            sending = false;
            yielding = false;
            var finished = task;
            task = null;
            bool aborted = cancel.IsCancellationRequested;
            cancel.Dispose();
            cancel = null;
            if (aborted || finished.IsCanceled) return;
            var result = finished.IsFaulted ? new Snapshot { Error = finished.Exception.GetBaseException().Message } : finished.Result;
            if (wasAway)
            {
                AwayComplete(result, now);
                return;
            }
            if (result.SampleOnly)
            {
                if (!sampleError && result.Error != null) Log.Write("播放状态暂不可用 " + result.Error);
                sampleError = result.Error != null;
                ObservePlayback(result.Usage, now, now);
                return;
            }
            if (result.Locked)
            {
                schedule.SetLocked(true, now);
                checkSession = 0;
                return;
            }
            bool verifying = schedule.VerifyUntil != 0;
            schedule.Observe(result.State, now);
            if (wasYielding)
            {
                handoff.Released(now);
                schedule.Cancel();
                schedule.NextRead = now + 350;
                if (result.Yielded)
                {
                    confirmRelease = now + 8000;
                    demandDuringRelease = false;
                    Log.Write("无声会话占用，仅请求释放播放端");
                }
                else Log.Write("未释放，设备或播放状态已变 " + result.Error);
            }
            else if (wasSending && result.Requested)
            {
                schedule.Sent(now);
                sentAt = now;
                confirmRelease = 0;
                Log.Write("已提交后台重连，触发至提交确认 " + (now - detectedAt) + " ms");
            }
            else if (result.Skipped)
            {
                schedule.Cancel();
                handoff.RecheckPlayback();
            }
            else if (wasSending && result.State != State.Ready) schedule.Failed(now);
            if (!wasYielding && !wasSending && result.Link.HasValue)
                schedule.CheckMedia(result.Link.Value, !cfg.ReleaseOnSilence, now);
            if (!wasYielding && confirmRelease != 0)
            {
                if (result.State == State.Offline)
                {
                    Log.Write("电脑播放端已释放，蓝牙连接=" + result.Link);
                    confirmRelease = 0;
                    if (demandDuringRelease && handoff.Recent(now) && !wasSending)
                    {
                        detectedAt = now;
                        schedule.Trigger(Reason.Playback, now);
                    }
                }
                else if (now >= confirmRelease)
                {
                    Log.Write("尚未确认释放");
                    confirmRelease = 0;
                }
                else schedule.NextRead = now + 600;
            }
            if (result.State == State.Offline && !handoff.Demand && !schedule.AllowSilent && schedule.VerifyUntil == 0)
            {
                waitingForSound = true;
                if (schedule.Pending == Reason.Dropped || schedule.Pending == Reason.Retry) schedule.Cancel();
            }
            if (result.State == State.Ready) waitingForSound = false;
            detail = result.Status;
            string message = detail + " 蓝牙=" + (result.Link.HasValue ? result.Link.Value.ToString() : "未知") + " " + result.Error;
            if (message != lastMessage || wasSending || (verifying && schedule.VerifyUntil == 0))
            {
                Log.Write(message.Trim());
                lastMessage = message;
            }
            if (verifying && schedule.VerifyUntil == 0)
                Log.Write(result.State == State.Ready ? "播放端已就绪，提交确认后 " + (now - sentAt) + " ms" : "未确认连接");
            if (schedule.Pending == Reason.Retry && (wasSending || verifying))
                Log.Write("下次重试 " + DateTime.Now.AddMilliseconds(schedule.Due - now).ToString("HH:mm:ss"));
            if (result.State == State.Unknown && result.Error != null) nextMonitor = Math.Min(nextMonitor, now + 60000);
            UpdateMenu();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                timer.Dispose();
                SystemEvents.SessionSwitch -= Switched;
                SystemEvents.PowerModeChanged -= PowerChanged;
                if (display != null) display.Dispose();
                Abort();
                peaks.Dispose();
                monitor.Dispose();
                icon.Visible = false;
                icon.Dispose();
                menu.Dispose();
                normal.Dispose();
                ready.Dispose();
                paused.Dispose();
                waiting.Dispose();
                Log.Write("托盘已退出");
            }
            base.Dispose(disposing);
        }
    }
}
