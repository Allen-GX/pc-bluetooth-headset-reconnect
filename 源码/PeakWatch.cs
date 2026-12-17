using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace FreeClip
{
    static partial class Audio
    {
        // Keep meter calls independent of Bluetooth enumeration and driver delays.
        // COM references are created, used and released on this MTA thread only.
        internal sealed class PeakWatch : IDisposable
        {
            sealed class OutputMeter : IDisposable
            {
                public IMeter Meter;
                public IVolume Volume;
                public void Dispose() { Release(Volume); Release(Meter); }
            }

            readonly Dictionary<string, OutputMeter> outputs = new Dictionary<string, OutputMeter>();
            readonly Thread thread;
            volatile bool stopping, enabled;
            int refresh;
            long pulse = -1;
            public long LastPeak { get { return Interlocked.Read(ref pulse); } }

            public PeakWatch()
            {
                thread = new Thread(Run) { IsBackground = true, Name = "Output levels" };
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
            }

            public void Enable(bool value)
            {
                if (value == enabled) return;
                enabled = value;
                Invalidate();
            }

            public void Invalidate() { Interlocked.Exchange(ref refresh, 1); }

            void Reset()
            {
                foreach (var output in outputs.Values) output.Dispose();
                outputs.Clear();
            }

            void Bind(IDevices devices, int role)
            {
                IEndpoint endpoint = null;
                try
                {
                    devices.GetDefaultAudioEndpoint(0, role, out endpoint);
                    string id;
                    endpoint.GetId(out id);
                    if (outputs.ContainsKey(id)) return;
                    var output = new OutputMeter();
                    try
                    {
                        output.Meter = (IMeter)Activate(endpoint, typeof(IMeter));
                        output.Volume = (IVolume)Activate(endpoint, typeof(IVolume));
                        outputs.Add(id, output);
                    }
                    catch { output.Dispose(); throw; }
                }
                catch (COMException) { } // There may be no default device for this role.
                finally { Release(endpoint); }
            }

            void Run()
            {
                long refreshAt = 0;
                try
                {
                    while (!stopping)
                    {
                        if (!enabled)
                        {
                            Reset();
                            Thread.Sleep(50);
                            continue;
                        }
                        long now = Session.GetTickCount64();
                        try
                        {
                            if (Interlocked.Exchange(ref refresh, 0) != 0 || now >= refreshAt)
                            {
                                Reset();
                                var devices = (IDevices)new Enumerator();
                                try { Bind(devices, 1); Bind(devices, 2); Bind(devices, 0); }
                                finally { Release(devices); }
                                refreshAt = now + (outputs.Count == 0 ? 500 : 5000);
                            }
                            foreach (var output in outputs.Values)
                            {
                                float peak;
                                output.Meter.GetPeakValue(out peak);
                                if (peak >= Threshold && Unmuted(output.Volume))
                                {
                                    if (enabled) Interlocked.Exchange(ref pulse, now);
                                    break;
                                }
                            }
                        }
                        catch (Exception)
                        {
                            // Audio service restarts invalidate all cached interfaces.
                            Reset();
                            refreshAt = now + 500;
                        }
                        Thread.Sleep(20);
                    }
                }
                finally { Reset(); }
            }

            public void Dispose()
            {
                stopping = true;
                thread.Join(250);
            }
        }
    }
}
