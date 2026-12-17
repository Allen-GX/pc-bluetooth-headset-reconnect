using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FreeClip
{
    // Only read the local cache. Never scan for new devices or change pairing/services.
    static class Bluetooth
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Search
        {
            public int Size, Authenticated, Remembered, Unknown, Connected, Inquiry;
            public byte Timeout;
            public IntPtr Radio;
        }

        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        struct Device
        {
            public int Size;
            public ulong Address;
            public uint Class;
            public int Connected, Remembered, Authenticated;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst=16)] public ushort[] Times;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=248)] public string Name;
        }

        [DllImport("bthprops.cpl", SetLastError=true)] static extern IntPtr BluetoothFindFirstDevice(ref Search search, ref Device device);
        [DllImport("bthprops.cpl", SetLastError=true)] static extern bool BluetoothFindNextDevice(IntPtr handle, ref Device device);
        [DllImport("bthprops.cpl")] static extern bool BluetoothFindDeviceClose(IntPtr handle);

        static IEnumerable<Device> Paired()
        {
            var s = new Search { Size = Marshal.SizeOf(typeof(Search)), Authenticated = 1, Remembered = 1, Connected = 1 };
            var d = new Device { Size = Marshal.SizeOf(typeof(Device)), Times = new ushort[16] };
            IntPtr handle = BluetoothFindFirstDevice(ref s, ref d);
            if (handle == IntPtr.Zero) yield break;
            try
            {
                do {
                    if (d.Authenticated != 0) yield return d;
                } while (BluetoothFindNextDevice(handle, ref d));
            }
            finally { BluetoothFindDeviceClose(handle); }
        }

        public static bool? Connected(ulong address)
        {
            foreach (var d in Paired())
                if (d.Address == address) return d.Connected != 0;
            return null;
        }

        public static HashSet<ulong> FreeClips()
        {
            var matches = new HashSet<ulong>();
            foreach (var d in Paired())
                if (d.Address != 0 && Pairing.Match(d.Name)) matches.Add(d.Address);
            return matches;
        }
    }

    static class Session
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public int Size; public uint Tick; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Input input);
        [DllImport("kernel32.dll")] public static extern long GetTickCount64();
        [DllImport("wtsapi32.dll", SetLastError=true)]
        static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr data, out int size);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr data);

        public static long Idle
        {
            get
            {
                var input = new Input { Size = Marshal.SizeOf(typeof(Input)) };
                return GetLastInputInfo(ref input) ? unchecked((uint)Environment.TickCount - input.Tick) : 0;
            }
        }

        public static bool Unlocked() { return LockState() == 1; }
        public static bool Locked() { return LockState() == 0; }

        static int LockState()
        {
            IntPtr data;
            int size;
            // WTSSessionInfoEx on x64: DWORD level, alignment, session ID, state, flags.
            if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 25, out data, out size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (size < 20 || Marshal.ReadInt32(data) != 1) throw new InvalidOperationException("WTS session info");
                // A disconnected session or an unknown flag is not a confirmed lock.
                return Marshal.ReadInt32(data, 12) == 0 ? Marshal.ReadInt32(data, 16) : -1;
            }
            finally { WTSFreeMemory(data); }
        }
    }
}
