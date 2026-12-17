using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FreeClip
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class Enumerator {}

    // Keep the COM methods in SDK vtable order. void declarations translate HRESULT failures.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices
    {
        void EnumAudioEndpoints(int flow, int mask, out IDevicesList list);
        void GetDefaultAudioEndpoint(int flow, int role, out IEndpoint endpoint);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IEndpoint device);
        void RegisterEndpointNotificationCallback(IChanges callback);
        void UnregisterEndpointNotificationCallback(IChanges callback);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevicesList
    {
        void GetCount(out int count);
        void Item(int index, out IEndpoint device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEndpoint
    {
        void Activate(ref Guid iid, int context, IntPtr args, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        void OpenPropertyStore(int mode, out IProps props);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [StructLayout(LayoutKind.Sequential, Pack=4)]
    public struct Key { public Guid Set; public uint Id; }

    [StructLayout(LayoutKind.Explicit, Size=24)]
    struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Data;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProps
    {
        void GetCount(out uint count);
        void GetAt(uint index, out Key key);
        void GetValue(ref Key key, out Variant value);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITopology
    {
        void GetConnectorCount(out uint count);
        void GetConnector(uint index, out IConnector connector);
    }

    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IConnector
    {
        void GetConnectorType(out int type);
        void GetDataFlow(out int flow);
        void ConnectTo(IConnector to);
        void Disconnect();
        void IsConnected(out int connected);
        void GetConnectedTo(out IConnector peer);
        void GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KsRequest { public Guid Set; public uint Id, Flags; }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KsRequest request, int length, IntPtr data, int size, out uint returned);
    }

    [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IChanges
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, Key key);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Changes : IChanges, IDisposable
    {
        IDevices devices;
        int dirty;
        public void Start()
        {
            devices = (IDevices)new Enumerator();
            devices.RegisterEndpointNotificationCallback(this);
        }
        public bool Pending { get { return System.Threading.Interlocked.Exchange(ref dirty, 0) != 0; } }
        public int OnDeviceStateChanged(string id, int state) { System.Threading.Interlocked.Exchange(ref dirty, 1); return 0; }
        public int OnDeviceAdded(string id) { return OnDeviceStateChanged(id, 0); }
        public int OnDeviceRemoved(string id) { return OnDeviceStateChanged(id, 0); }
        public int OnDefaultDeviceChanged(int flow, int role, string id) { return OnDeviceStateChanged(id, 0); }
        public int OnPropertyValueChanged(string id, Key key) { return 0; }
        public void Dispose()
        {
            if (devices == null) return;
            try { devices.UnregisterEndpointNotificationCallback(this); }
            catch (COMException) {}
            Marshal.ReleaseComObject(devices);
            devices = null;
        }
    }

    sealed class Output
    {
        public string Id;
        public int State;
        public bool Capture;
        public bool? Default;
        public const int Active = 1, Disabled = 2, Missing = 4, Unplugged = 8;
    }

    enum DriverAction : uint { Reconnect = 0, Release = 1 }

    static partial class Audio
    {
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref Variant value);
        static readonly Guid ContainerKey = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c");
        static readonly Guid BtAudio = new Guid("7fa06c40-b8f6-4c7e-8556-e8c33a12e54d");

        static void Release(object com) { if (com != null) Marshal.ReleaseComObject(com); }

        static Guid Container(IEndpoint endpoint)
        {
            IProps props = null;
            try
            {
                endpoint.OpenPropertyStore(0, out props);
                Key key = new Key { Set = ContainerKey, Id = 2 };
                Variant value;
                props.GetValue(ref key, out value);
                try
                {
                    if (value.Type == 72 && value.Data != IntPtr.Zero)
                        return (Guid)Marshal.PtrToStructure(value.Data, typeof(Guid));
                    return Guid.Empty;
                }
                finally { PropVariantClear(ref value); }
            }
            finally { Release(props); }
        }

        // Windows can publish a separate, active Hands-Free render endpoint for
        // the same container while the A2DP Audio Sink is still unplugged.
        internal static bool MediaConnector(string id)
        {
            return id != null && id.IndexOf(@"bthenum#{0000110b-0000-1000-8000-00805f9b34fb}",
                StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool MediaEndpoint(IEndpoint endpoint)
        {
            ITopology topology = null;
            try
            {
                topology = (ITopology)Activate(endpoint, typeof(ITopology));
                uint count;
                topology.GetConnectorCount(out count);
                for (uint i = 0; i < count; ++i)
                {
                    IConnector connector = null;
                    try
                    {
                        topology.GetConnector(i, out connector);
                        string id;
                        connector.GetDeviceIdConnectedTo(out id);
                        if (MediaConnector(id)) return true;
                    }
                    finally { Release(connector); }
                }
                return false;
            }
            finally { Release(topology); }
        }

        static string DefaultOutput(IDevices devices)
        {
            IEndpoint endpoint = null;
            try
            {
                devices.GetDefaultAudioEndpoint(0, 1, out endpoint);
                string id;
                endpoint.GetId(out id);
                return id;
            }
            catch (COMException) { return null; }
            finally { Release(endpoint); }
        }

        public static List<Output> Find(Guid target, bool capture = false)
        {
            if (target == Guid.Empty) throw new ArgumentException("Missing headset ID");
            var result = new List<Output>();
            IDevices devices = (IDevices)new Enumerator();
            IDevicesList list = null;
            try
            {
                devices.EnumAudioEndpoints(capture ? 1 : 0, 15, out list);
                int count;
                list.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IEndpoint endpoint = null;
                    try
                    {
                        list.Item(i, out endpoint);
                        if (Container(endpoint) != target) continue;
                        if (!capture && !MediaEndpoint(endpoint)) continue;
                        Output output = new Output { Capture = capture };
                        endpoint.GetState(out output.State);
                        endpoint.GetId(out output.Id);
                        if (!capture && output.State == Output.Active)
                        {
                            string current = DefaultOutput(devices);
                            if (current != null) output.Default = String.Equals(output.Id, current, StringComparison.OrdinalIgnoreCase);
                        }
                        result.Add(output);
                    }
                    catch (COMException) { } // A different device can disappear during enumeration.
                    finally { Release(endpoint); }
                }
            }
            finally { Release(list); Release(devices); }
            return result;
        }

        static object Activate(IEndpoint device, Type type)
        {
            object value;
            Guid iid = type.GUID;
            device.Activate(ref iid, 23, IntPtr.Zero, out value);
            return value;
        }

        // BASICSUPPORT is read-only. GET requests a single action on this filter.
        public static int Visit(Guid target, Output output, bool request, Action<string> trace,
            System.Threading.CancellationToken cancel = default(System.Threading.CancellationToken),
            DriverAction action = DriverAction.Reconnect, Func<bool> stillAway = null)
        {
            IDevices devices = (IDevices)new Enumerator();
            IEndpoint endpoint = null;
            ITopology topo = null;
            try
            {
                devices.GetDevice(output.Id, out endpoint);
                if (target == Guid.Empty || Container(endpoint) != target) throw new InvalidOperationException("Target changed");
                topo = (ITopology)Activate(endpoint, typeof(ITopology));
                uint count;
                topo.GetConnectorCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IConnector connector = null;
                    IEndpoint filter = null;
                    IKsControl control = null;
                    try
                    {
                        topo.GetConnector(i, out connector);
                        string id;
                        connector.GetDeviceIdConnectedTo(out id);
                        if (trace != null) trace(id);
                        if (!output.Capture && !MediaConnector(id)) continue;
                        devices.GetDevice(id, out filter);
                        control = (IKsControl)Activate(filter, typeof(IKsControl));
                        var prop = new KsRequest { Set = BtAudio, Id = (uint)action, Flags = 0x200 };
                        uint bytes;
                        int length = Marshal.SizeOf(typeof(KsRequest));
                        IntPtr buffer = Marshal.AllocCoTaskMem(4);
                        try
                        {
                            int hr = control.KsProperty(ref prop, length, buffer, 4, out bytes);
                            if (trace != null) trace(String.Format("BASICSUPPORT hr={0:X8} bytes={1} mask={2}", hr, bytes, bytes >= 4 ? Marshal.ReadInt32(buffer) : 0));
                            if (hr < 0 || bytes < 4 || (Marshal.ReadInt32(buffer) & 1) == 0) continue;
                        }
                        finally { Marshal.FreeCoTaskMem(buffer); }
                        if (!request) return 0;
                        int state;
                        endpoint.GetState(out state);
                        int expected = action == DriverAction.Release ? Output.Active : Output.Unplugged;
                        if (state != expected) return 1;
                        cancel.ThrowIfCancellationRequested();
                        if (stillAway != null)
                        {
                            if (action != DriverAction.Release || !stillAway()) return 1;
                        }
                        else if (!Session.Unlocked()) return 1;
                        cancel.ThrowIfCancellationRequested();
                        prop.Flags = 1;
                        return control.KsProperty(ref prop, length, IntPtr.Zero, 0, out bytes);
                    }
                    finally { Release(control); Release(filter); Release(connector); }
                }
                return unchecked((int)0x80004001);
            }
            finally { Release(topo); Release(endpoint); Release(devices); }
        }
    }
}
