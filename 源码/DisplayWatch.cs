using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FreeClip
{
    // Session display changes also occur when the desktop never locks.
    sealed class DisplayWatch : NativeWindow, IDisposable
    {
        static readonly Guid SessionDisplay = new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
        const int PowerBroadcast = 0x218, PowerSettingChange = 0x8013;
        readonly Action<bool> changed;
        IntPtr registration;

        [DllImport("user32.dll", SetLastError=true)]
        static extern IntPtr RegisterPowerSettingNotification(IntPtr window, ref Guid setting, uint flags);
        [DllImport("user32.dll")]
        static extern bool UnregisterPowerSettingNotification(IntPtr registration);

        public DisplayWatch(Action<bool> changed)
        {
            this.changed = changed;
            CreateHandle(new CreateParams { Caption = "FreeClip.DisplayWatch", Style = 0 });
            Guid setting = SessionDisplay;
            registration = RegisterPowerSettingNotification(Handle, ref setting, 0);
            if (registration == IntPtr.Zero)
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                DestroyHandle();
                throw error;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == PowerBroadcast && message.WParam == (IntPtr)PowerSettingChange &&
                message.LParam != IntPtr.Zero)
            {
                // POWERBROADCAST_SETTING: GUID, DWORD DataLength, DWORD display state.
                IntPtr data = message.LParam;
                if ((Guid)Marshal.PtrToStructure(data, typeof(Guid)) == SessionDisplay &&
                    Marshal.ReadInt32(data, 16) == 4)
                {
                    int state = Marshal.ReadInt32(data, 20);
                    if (state >= 0 && state <= 2) changed(state == 0);
                    message.Result = (IntPtr)1;
                    return;
                }
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (registration != IntPtr.Zero) UnregisterPowerSettingNotification(registration);
            registration = IntPtr.Zero;
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}
