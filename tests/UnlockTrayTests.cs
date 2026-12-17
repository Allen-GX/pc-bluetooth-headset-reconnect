using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FreeClip
{
    // Exercise the tray event loop with a real clock and no access to the Bluetooth driver.
    static class Session
    {
        static readonly Stopwatch watch = Stopwatch.StartNew();
        public static bool IsLocked;
        public static long GetTickCount64() { return watch.ElapsedMilliseconds; }
        public static bool Unlocked() { return !IsLocked; }
        public static bool Locked() { return IsLocked; }
        public static long Idle { get { return 0; } }
    }
    static class Bluetooth { public static bool? Connected(ulong address) { return Audio.Ready || Audio.Voice; } }
    static class Pairing
    {
        public static Headset Discover(out string status)
        {
            status = "test";
            return new Headset(Guid.NewGuid(),1);
        }
    }
    sealed class Changes
    {
        public bool Pending { get { return false; } }
        public void Start() { }
        public void Dispose() { }
    }
    class Output
    {
        public const int Active=1, Disabled=2, Unplugged=8;
        public bool? Default = null;
        public int State;
        public bool Capture;
    }
    enum DriverAction { Reconnect, Release }
    class Usage { public bool Target, Stream, Mic, Sound, Call; }
    static class Audio
    {
        public static volatile bool Ready, Voice;
        public static int Releases;
        public static volatile bool Calling;
        public static int Calls;
        public static long RequestedAt;
        public sealed class PeakWatch
        {
            public long LastPeak { get { return -1; } }
            public void Enable(bool value) { }
            public void Invalidate() { }
            public void Dispose() { }
        }
        public static Usage ReadUsage(Guid id, Action<string> trace=null, bool offline=false)
        {
            return new Usage { Target=Ready, Stream=true, Mic=Calling, Sound=false, Call=false };
        }
        public static List<Output> Find(Guid id, bool capture=false)
        {
            return new List<Output> { new Output { Capture=capture, State=(capture ? Voice : Ready) ? Output.Active : Output.Unplugged } };
        }
        public static int Visit(Guid id, Output endpoint, bool send, Action<string> trace,
                                CancellationToken token, DriverAction action=DriverAction.Reconnect, Func<bool> stillAway=null)
        {
            token.ThrowIfCancellationRequested();
            if (action==DriverAction.Release)
            {
                if (stillAway==null || !stillAway()) throw new Exception("unexpected release");
                if (endpoint.Capture) Voice=false;
                else Ready=false;
                ++Releases;
                return 0;
            }
            ++Calls;
            RequestedAt = Session.GetTickCount64();
            Ready = Voice = true;
            return 0;
        }
    }
    static class UnlockTrayTests
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        static void Notify(Tray tray, bool locked)
        {
            Session.IsLocked = locked;
            var reason = locked ? SessionSwitchReason.SessionLock : SessionSwitchReason.SessionUnlock;
            typeof(Tray).GetMethod("Switched",Private).Invoke(tray, new object[] { null, new SessionSwitchEventArgs(reason) });
        }
        static void Display(Tray tray, int value)
        {
            var display = (DisplayWatch)typeof(Tray).GetField("display",Private).GetValue(tray);
            if (display==null) throw new Exception("No registered display watcher");
            IntPtr packet = Marshal.AllocHGlobal(24);
            try
            {
                Marshal.StructureToPtr(new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5"),packet,false);
                Marshal.WriteInt32(packet,16,4);
                Marshal.WriteInt32(packet,20,value);
                var message = Message.Create(display.Handle,0x218,(IntPtr)0x8013,packet);
                typeof(DisplayWatch).GetMethod("WndProc",Private).Invoke(display,new object[] { message });
            }
            finally { Marshal.FreeHGlobal(packet); }
        }
        [STAThread] static void Main()
        {
            typeof(Startup).GetField("Shortcut",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"test-unlock.lnk"));
            new Config { Enabled=true }.Save();
            using (var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
            using (var tray=new Tray(signal))
            using (var timer=new System.Windows.Forms.Timer { Interval=250 })
            {
                ((NotifyIcon)typeof(Tray).GetField("icon",Private).GetValue(tray)).Visible=false;
                long unlocked=0, screenOn=0, firstDelay=0;
                string error=null;
                int phase=0;
                timer.Tick += delegate {
                    if (phase==0) Display(tray,1);
                    if (phase==1)
                    {
                        Audio.Ready=Audio.Voice=true;
                        Display(tray,2);
                    }
                    if (phase==2) {
                        if (Audio.Releases!=0) error="dim disconnected audio";
                        Display(tray,0);
                    }
                    if (phase==4) {
                        if (Audio.Releases!=2 || Audio.Ready || Audio.Voice) error="screen-off did not release both";
                        Notify(tray,true);
                    }
                    if (phase==5) Display(tray,1);
                    if (phase==11)
                    {
                        if (Audio.Calls!=0 || Audio.Releases!=2) error="reconnect or duplicate release while locked";
                        unlocked=Session.GetTickCount64();
                        Notify(tray,false);
                    }
                    if (phase==12)
                        typeof(Tray).GetMethod("PowerChanged",Private).Invoke(tray,
                            new object[] { null,new PowerModeChangedEventArgs(PowerModes.Resume) });
                    if (phase==18)
                    {
                        firstDelay=Audio.RequestedAt-unlocked;
                        if (Audio.Calls!=1 || firstDelay<1000 || firstDelay>1500) error="unlock timing";
                        Audio.Calling=true;
                        Notify(tray,true);
                    }
                    if (phase==20)
                    {
                        if (Audio.Releases!=2 || !Audio.Ready) error="call interrupted";
                        Audio.Calling=false;
                    }
                    if (phase==29)
                    {
                        if (Audio.Releases!=4 || Audio.Ready) error="lock did not release after call";
                        Display(tray,0);
                        Notify(tray,false);
                    }
                    if (phase==35)
                    {
                        if (Audio.Calls!=1) error="reconnected before screen-on";
                        screenOn=Session.GetTickCount64();
                        Display(tray,1);
                    }
                    if (++phase>=43) tray.ExitThread();
                };
                timer.Start();
                Application.Run(tray);
                long delay=Audio.RequestedAt-screenOn;
                Console.WriteLine("Unlock {0} ms, display-on {1} ms, reconnects {2}, profiles released {3}",firstDelay,delay,Audio.Calls,Audio.Releases);
                if (error!=null || !Audio.Ready || delay<1000 || delay>1500 || Audio.Calls!=2)
                {
                    Console.WriteLine("FAILED: "+error);
                    Environment.ExitCode=1;
                }
            }
        }
    }
}
