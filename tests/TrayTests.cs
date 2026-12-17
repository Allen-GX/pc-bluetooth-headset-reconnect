using FreeClip;
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;
class TrayTests
{
    static void Assert(bool ok,string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("OK " + name);
    }
    static ToolStripMenuItem Find(ContextMenuStrip menu,string label)
    {
        foreach(ToolStripItem item in menu.Items) if(item.Text == label) return (ToolStripMenuItem)item;
        throw new Exception("missing menu " + label);
    }
    [STAThread] static void Main()
    {
        string link = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke.lnk");
        typeof(Startup).GetField("Shortcut",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,link);
        Assert(!Startup.Exists,"isolated shortcut");
        var config = new Config { Enabled = false };
        config.Save();
        using (var signal = new EventWaitHandle(false,EventResetMode.AutoReset))
        using (var app = new Tray(signal))
        using (var timer = new System.Windows.Forms.Timer {Interval = 2100})
        {
            var menu=(ContextMenuStrip)typeof(Tray).GetField("menu",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(app);
            var icon=(NotifyIcon)typeof(Tray).GetField("icon",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(app);
            timer.Tick += delegate {
                timer.Stop();
                Console.WriteLine(icon.Text);
                Assert(icon.Visible && icon.Text.Contains("FreeClip 2"),"tray shown");
                var enable=Find(menu,"启用自动连接");
                var periodic=Find(menu,"每 20 分钟检查");
                var pause=Find(menu,"暂停 1 小时");
                var startup=Find(menu,"开机自启动");
                Assert(!enable.Checked && !periodic.Enabled,"read disabled state");
                enable.PerformClick();
                Assert(enable.Checked && periodic.Enabled && Config.Load().Enabled,"enable auto");
                var release=Find(menu,"静音占用时自动让给手机");
                Assert(!release.Checked,"keep media by default");
                release.PerformClick();
                Assert(Config.Load().ReleaseOnSilence,"handoff on");
                release.PerformClick();
                Assert(!Config.Load().ReleaseOnSilence,"handoff off");
                pause.PerformClick();
                Assert(pause.Text=="恢复自动连接" && Config.Load().PauseUntilUtc>DateTime.UtcNow.Ticks,"pause hour");
                pause.PerformClick();
                Assert(Config.Load().PauseUntilUtc==0,"resume");
                periodic.PerformClick();
                Assert(!Config.Load().PeriodicCheck,"disable periodic");
                periodic.PerformClick();
                Assert(Config.Load().PeriodicCheck,"restore periodic");
                enable.PerformClick();
                startup.PerformClick();
                Assert(Startup.Exists && File.Exists(link) && startup.Checked,"startup on");
                startup.PerformClick();
                Assert(!Startup.Exists && !startup.Checked,"startup off");
                Find(menu,"退出").PerformClick();
            };
            timer.Start();
            Application.Run(app);
            Console.WriteLine("OK tray exit");
        }
    }
}
