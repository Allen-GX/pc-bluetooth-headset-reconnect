using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FreeClip
{
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMeter { void GetPeakValue(out float peak); }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVolume
    {
        void Register(IntPtr callback);
        void Unregister(IntPtr callback);
        void Channels(out uint count);
        void SetVolume(float value, IntPtr context);
        void SetScalar(float value, IntPtr context);
        void GetVolume(out float value);
        void GetScalar(out float value);
        void SetChannel(uint channel, float value, IntPtr context);
        void SetChannelScalar(uint channel, float value, IntPtr context);
        void GetChannel(uint channel, out float value);
        void GetChannelScalar(uint channel, out float value);
        void SetMute(int mute, IntPtr context);
        void GetMute(out int mute);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessionManager
    {
        void GetSession(IntPtr session, uint flags, out IntPtr control);
        void GetSimpleVolume(IntPtr session, uint flags, out IntPtr volume);
        void GetSessionEnumerator(out ISessions sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions
    {
        void GetCount(out int count);
        void GetSession(int index, out ISessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessionControl { void GetState(out int state); }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessionOwner
    {
        void State(out int state);
        void Name(out IntPtr name);
        void SetName(IntPtr name, IntPtr guid);
        void Icon(out IntPtr name);
        void SetIcon(IntPtr name, IntPtr guid);
        void GetGroup(out Guid guid);
        void SetGroup(IntPtr guid, IntPtr context);
        void Register(IntPtr ptr);
        void Unregister(IntPtr ptr);
        void GetIdentifier(out IntPtr id);
        void GetInstance(out IntPtr id);
        [PreserveSig] int GetProcessId(out int pid);
    }

    sealed class Usage
    {
        public bool Sound, Mic, Stream, Target, HandsFree, Call;
    }

    static partial class Audio
    {
        static bool Meeting(ISessionControl session)
        {
            int pid;
            var owner = session as ISessionOwner;
            if (owner == null || owner.GetProcessId(out pid) < 0 || pid <= 0) return false;
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    string name = process.ProcessName;
                    return name.Equals("Feishu", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Lark", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        static bool InUse(IEndpoint endpoint, bool meetingsOnly = false)
        {
            ISessionManager manager = null;
            ISessions sessions = null;
            try
            {
                manager = (ISessionManager)Activate(endpoint, typeof(ISessionManager));
                manager.GetSessionEnumerator(out sessions);
                int count;
                sessions.GetCount(out count);
                for (int i = 0; i < count; ++i)
                {
                    ISessionControl session = null;
                    try
                    {
                        sessions.GetSession(i, out session);
                        int state;
                        session.GetState(out state);
                        if (state == 1 && (!meetingsOnly || Meeting(session))) return true;
                    }
                    finally { Release(session); }
                }
                return false;
            }
            finally { Release(sessions); Release(manager); }
        }

        const float Threshold = 0.0001f;
        static bool Unmuted(IVolume volume)
        {
            int muted;
            float level;
            volume.GetMute(out muted);
            volume.GetScalar(out level);
            return muted == 0 && level > 0;
        }

        // Never start a stream, open the microphone or inspect samples.
        static bool Audible(IEndpoint endpoint, Action<string> trace)
        {
            IMeter meter = null;
            IVolume volume = null;
            try
            {
                meter = (IMeter)Activate(endpoint, typeof(IMeter));
                float peak;
                meter.GetPeakValue(out peak);
                if (trace != null) trace("peak=" + peak);
                if (peak < Threshold) return false;
                volume = (IVolume)Activate(endpoint, typeof(IVolume));
                return Unmuted(volume);
            }
            finally { Release(volume); Release(meter); }
        }

        public static Usage ReadUsage(Guid target, Action<string> trace = null, bool knownOffline = false)
        {
            var usage = new Usage();
            IDevices devices = (IDevices)new Enumerator();
            IEndpoint render = null;
            IDevicesList inputs = null;
            try
            {
                try { devices.GetDefaultAudioEndpoint(0, 1, out render); }
                catch (COMException ex) { if (ex.ErrorCode != unchecked((int)0x80070490)) throw; }
                if (render != null)
                {
                    usage.Target = Container(render) == target && MediaEndpoint(render);
                    usage.Sound = Audible(render, trace);
                    if (usage.Target || trace != null) usage.Stream = InUse(render);
                }
                if (!usage.Target && !knownOffline)
                {
                    // A meeting or media player can be pinned to the headset instead of the default output.
                    foreach (var output in Find(target))
                    {
                        if (output.State != Output.Active) continue;
                        IEndpoint other = null;
                        try
                        {
                            devices.GetDevice(output.Id, out other);
                            usage.Target = true;
                            usage.Sound |= Audible(other, trace);
                            usage.Stream = InUse(other);
                        }
                        finally { Release(other); }
                    }
                }

                devices.EnumAudioEndpoints(1, Output.Active, out inputs);
                int count;
                inputs.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IEndpoint input = null;
                    try
                    {
                        inputs.Item(i, out input);
                        bool headset = Container(input) == target;
                        if (headset)
                        {
                            usage.HandsFree = true;
                            usage.Mic |= InUse(input);
                        }
                        if (!headset || usage.Mic) usage.Call |= InUse(input, true);
                    }
                    catch (COMException) { usage.Mic = true; } // Never drop a possible call during an endpoint change.
                    finally { Release(input); }
                }
                return usage;
            }
            finally { Release(inputs); Release(render); Release(devices); }
        }
    }
}
