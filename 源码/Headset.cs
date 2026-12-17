using System;
using System.Collections.Generic;
using System.Threading;

namespace FreeClip
{
    sealed class Snapshot
    {
        public State State;
        public bool? Link;
        public bool? DefaultOutput;
        public bool Requested;
        public bool Yielded, Skipped, SampleOnly;
        public bool ActiveProfiles;
        public Usage Usage;
        public string Error;
        public bool Locked;
        public string Status
        {
            get
            {
                switch (State)
                {
                    case State.Ready: return DefaultOutput == false ? "立体声可用 · 当前输出是其他设备" :
                        DefaultOutput == true ? "立体声已连接 · 默认输出" : "立体声已就绪";
                    case State.Offline: return Link == true ? "蓝牙已连接 · 立体声未连接" : "未连接";
                    case State.Disabled: return "播放设备已禁用";
                    case State.Missing: return "未找到立体声播放端";
                    default: return "暂时无法读取状态";
                }
            }
        }
    }

    sealed class Headset
    {
        readonly Guid target;
        readonly ulong address;
        public Headset(Guid container, ulong bluetoothAddress)
        {
            target = container;
            address = bluetoothAddress;
            if (target == Guid.Empty || address == 0 || address > 0xffffffffffffUL)
                throw new ArgumentException("Invalid headset identity");
        }

        public static State Evaluate(List<Output> outputs, bool? link)
        {
            if (outputs.Exists(o => o.State == Output.Active)) return State.Ready;
            if (outputs.Exists(o => o.State == Output.Unplugged)) return link.HasValue ? State.Offline : State.Unknown;
            return outputs.Exists(o => o.State == Output.Disabled) ? State.Disabled : State.Missing;
        }

        static bool Allowed(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return Session.Unlocked();
        }

        public Snapshot Sample(CancellationToken cancel, bool knownOffline)
        {
            var result = new Snapshot { SampleOnly = true };
            cancel.ThrowIfCancellationRequested();
            try { result.Usage = Audio.ReadUsage(target, null, knownOffline); }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }

        public Snapshot Yield(CancellationToken cancel)
        {
            var result = new Snapshot();
            try
            {
                if (!Allowed(cancel)) { result.Locked = true; return result; }
                result.Link = Bluetooth.Connected(address);
                var outputs = Audio.Find(target);
                result.State = Evaluate(outputs, result.Link);
                if (result.Link != true) return result;
                // Release only the render filter. The idle hands-free link can
                // keep the radio connected while the phone plays media.
                foreach (var profile in outputs)
                {
                    if (profile.State != Output.Active) continue;
                    var usage = Audio.ReadUsage(target);
                    if (usage.Mic || usage.Call || usage.Sound || !usage.Stream || !Allowed(cancel)) break;
                    int hr = Audio.Visit(target, profile, true, null, cancel, DriverAction.Release);
                    if (hr == 0) result.Yielded = true;
                    if (hr < 0) result.Error = "释放音频失败 0x" + hr.ToString("X8");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }

        // While away, a hands-free-only connection can still hold the headset.
        // Recheck before each driver request so waking up cancels a pending release.
        public Snapshot ReleaseAway(CancellationToken cancel, Func<bool> stillAway, bool verifyOnly)
        {
            var result = new Snapshot();
            try
            {
                cancel.ThrowIfCancellationRequested();
                if (!stillAway()) return result;
                result.Link = Bluetooth.Connected(address);
                var outputs = Audio.Find(target);
                result.State = Evaluate(outputs, result.Link);
                var profiles = Audio.Find(target, true);
                profiles.AddRange(outputs);
                result.ActiveProfiles = profiles.Exists(p => p.State == Output.Active);
                if (verifyOnly || result.Link != true || !result.ActiveProfiles) return result;
                foreach (var profile in profiles)
                {
                    if (profile.State != Output.Active) continue;
                    cancel.ThrowIfCancellationRequested();
                    if (!stillAway()) break;
                    var usage = Audio.ReadUsage(target);
                    if (usage.Mic || usage.Call)
                    {
                        result.Skipped = true;
                        break;
                    }
                    int hr = Audio.Visit(target, profile, true, null, cancel, DriverAction.Release, stillAway);
                    if (hr == 0) result.Yielded = true;
                    if (hr < 0) result.Error = "释放音频失败 0x" + hr.ToString("X8");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }

        public Snapshot Check(bool connect, CancellationToken cancel, bool allowSilent = false, bool recentPlayback = false,
            bool repairOnly = false)
        {
            var result = new Snapshot();
            try
            {
                if (!Allowed(cancel)) { result.Locked = true; return result; }
                var outputs = Audio.Find(target);
                result.Link = Bluetooth.Connected(address);
                result.State = Evaluate(outputs, result.Link);
                if (result.State == State.Ready) result.DefaultOutput = outputs.Find(o => o.State == Output.Active).Default;
                if (!connect || result.State != State.Offline) return result;
                if (repairOnly && result.Link != true) { result.Skipped = true; return result; }

                // Re-read before sending. Windows may have finished its own reconnect during enumeration.
                outputs = Audio.Find(target);
                result.State = Evaluate(outputs, result.Link);
                if (result.State == State.Ready) result.DefaultOutput = outputs.Find(o => o.State == Output.Active).Default;
                if (result.State != State.Offline) return result;
                // A short alert may have finished between detection and this check.
                if (!allowSilent && !recentPlayback)
                {
                    var usage = Audio.ReadUsage(target);
                    if (!usage.Sound && !usage.Call)
                    {
                        result.Skipped = true;
                        return result;
                    }
                }
                if (!Allowed(cancel)) { result.Locked = true; return result; }
                var playback = outputs.Find(o => o.State == Output.Unplugged);
                int hr = Audio.Visit(target, playback, true, null, cancel);
                if (hr < 0)
                {
                    result.Error = "播放端重连请求失败 0x" + hr.ToString("X8");
                    return result;
                }
                if (hr == 1)
                {
                    result.State = Evaluate(Audio.Find(target), result.Link);
                    return result;
                }
                result.Requested = true;
                // Windows exposes a separate hands-free filter. Only touch it if it is still unplugged.
                var handsFree = Audio.Find(target, true).Find(o => o.State == Output.Unplugged);
                if (handsFree != null && Allowed(cancel))
                {
                    int voice = Audio.Visit(target, handsFree, true, null, cancel);
                    if (voice < 0) result.Error = "通话端重连请求失败 0x" + voice.ToString("X8");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result.Error = ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + " " + ex.Message;
            }
            return result;
        }
    }
}
