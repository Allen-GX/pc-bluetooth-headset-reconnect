using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FreeClip
{
    sealed class Config
    {
        public bool Enabled = true;
        public bool PeriodicCheck = true;
        public bool ReleaseOnSilence = false;
        public bool AutoStart;
        public long PauseUntilUtc;

        static readonly string FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
        public static Config Load()
        {
            var config = File.Exists(FileName) ?
                new JavaScriptSerializer().Deserialize<Config>(File.ReadAllText(FileName, Encoding.UTF8)) :
                new Config();
            if (config == null) throw new InvalidDataException("config.json");
            if (config.PauseUntilUtc < 0 || config.PauseUntilUtc > DateTime.MaxValue.Ticks)
                config.PauseUntilUtc = 0;
            config.AutoStart = Startup.Exists;
            return config;
        }

        public void Save()
        {
            var temp = FileName + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), Encoding.UTF8);
            if (File.Exists(FileName)) File.Replace(temp, FileName, null);
            else File.Move(temp, FileName);
        }
    }

    static class Startup
    {
        static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "耳机自连.lnk");
        public static bool Exists { get { return File.Exists(Shortcut); } }

        // Upgrade only the existing launcher for this installation. Never change another shortcut's target.
        public static void Set(bool on)
        {
            if (!on && !Exists) return;
            dynamic shell = null;
            dynamic link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                link = shell.CreateShortcut(Shortcut);
                if (Exists)
                {
                    bool ours = String.Equals((string)link.TargetPath, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
                    string legacy = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "耳机自连.ps1");
                    bool old = String.Equals(Path.GetFileName((string)link.TargetPath), "powershell.exe", StringComparison.OrdinalIgnoreCase) &&
                        ((string)link.Arguments).Trim().TrimEnd('"').EndsWith(legacy, StringComparison.OrdinalIgnoreCase);
                    if (!ours && !old) throw new IOException("同名启动项属于其他程序");
                    if (ours && on && String.IsNullOrEmpty((string)link.Arguments)) return;
                }
                if (!on) { File.Delete(Shortcut); return; }
                link.TargetPath = Application.ExecutablePath;
                link.Arguments = "";
                link.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                link.IconLocation = Application.ExecutablePath + ",0";
                link.Description = "耳机自连 · HUAWEI FreeClip 2";
                link.Save();
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }
    }

    static class Log
    {
        public static readonly string FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ear-auto-connect.log");
        public static void Write(string message)
        {
            try
            {
                var file = new FileInfo(FileName);
                if (file.Exists && file.Length > 512 * 1024)
                {
                    string backup = FileName + ".1";
                    if (File.Exists(backup)) File.Replace(FileName, backup, null);
                    else File.Move(FileName, backup);
                }
                File.AppendAllText(FileName, DateTime.Now.ToString("[yyyy-MM-dd HH:mm:ss.fff] ") + message + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
        }
    }
}
