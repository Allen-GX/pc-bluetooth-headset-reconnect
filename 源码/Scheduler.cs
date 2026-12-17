using System;

namespace FreeClip
{
    enum State { Unknown, Missing, Disabled, Offline, Ready }
    enum Reason { None, Startup, Unlock, Resume, Return, Dropped, Periodic, Retry, Enable, Manual, Playback, Repair }
    enum Work { None, Check, Connect }

    // All scheduling runs on the tray thread. Deadlines use uptime, never a saved wall-clock timestamp.
    sealed class Scheduler
    {
        public const long Period = 20 * 60 * 1000;
        public const long Away = 90000;
        const long Never = long.MaxValue;
        static readonly long[] Backoff = { 30000, 120000 };
        public bool Enabled, Periodic, Locked;
        public State Current = State.Unknown;
        public Reason Pending, LastReason;
        // Silent permission applies to this one check, never to subsequent retries.
        public bool AllowSilent { get { return Pending == Reason.Unlock || Pending == Reason.Manual || Pending == Reason.Repair; } }
        public long Due = Never, VerifyUntil, NextPeriodic, NextRead;
        public int Failures;
        long lastAttempt = -60000;
        long lastIdle;
        long grace, nextDrop;
        bool repairAttempted;

        public Scheduler(bool enabled, bool periodic, long now)
        {
            Enabled = enabled;
            Periodic = periodic;
            NextPeriodic = now + Period;
            Trigger(Reason.Startup, now);
        }

        public void Cancel()
        {
            Pending = Reason.None;
            Due = Never;
            VerifyUntil = 0;
            Failures = 0;
        }

        public void SetLocked(bool locked, long now)
        {
            if (Locked == locked) return;
            Locked = locked;
            Cancel();
            lastIdle = 0;
            if (!locked) Trigger(Reason.Unlock, now);
        }

        public void SetPeriodic(bool on, long now)
        {
            Periodic = on;
            NextPeriodic = now + Period;
            if (!on && (Pending == Reason.Periodic || (Pending == Reason.Retry && LastReason == Reason.Periodic)))
                Cancel();
        }

        public void Trigger(Reason reason, long now)
        {
            if (Locked || (!Enabled && reason != Reason.Manual)) return;
            if (reason == Reason.Playback && (VerifyUntil != 0 || Pending == Reason.Playback)) return;
            // A throttled sound must not postpone the one-shot unlock check.
            if (reason == Reason.Playback && Pending == Reason.Unlock && now < lastAttempt + 5000) return;
            if (Pending == Reason.Manual && reason != Reason.Manual) return;
            if (reason == Reason.Periodic && (!Periodic || Pending != Reason.None || VerifyUntil != 0)) return;
            if (reason == Reason.Dropped && (Pending != Reason.None || VerifyUntil != 0 || now < nextDrop)) return;
            if (reason == Reason.Return && (now < grace || VerifyUntil != 0 || Pending == Reason.Playback || AllowSilent)) return;
            if (reason == Reason.Manual && VerifyUntil != 0) return;
            if (reason == Reason.Resume && Pending == Reason.Unlock) return;
            if (reason != Reason.Retry)
            {
                Failures = 0;
                LastReason = reason;
            }
            long delay = 0;
            switch (reason)
            {
                case Reason.Resume: case Reason.Startup: delay = 5000; break;
                case Reason.Unlock: case Reason.Return: delay = 1000; break;
                case Reason.Repair: delay = 1200; break;
                case Reason.Dropped: delay = 4000; break;
                case Reason.Enable: delay = 1000; break;
            }
            if (reason == Reason.Unlock || reason == Reason.Resume || reason == Reason.Startup)
            {
                VerifyUntil = 0;
                grace = now + delay;
                NextPeriodic = now + Period;
            }
            Pending = reason;
            Due = now + delay;
            if (reason != Reason.Unlock)
                Due = Math.Max(Due, lastAttempt + (reason == Reason.Manual || reason == Reason.Playback ? 5000 : 15000));
            NextRead = now;
        }

        public void Activity(long now, long idle)
        {
            if (lastIdle >= Away && idle < 5000) Trigger(Reason.Return, now);
            lastIdle = idle;
        }

        public Work Next(long now, bool recent)
        {
            if (Locked) return Work.None;
            if (Enabled && Periodic && now >= NextPeriodic)
            {
                NextPeriodic = now + Period;
                Trigger(Reason.Periodic, now);
            }
            if (Pending != Reason.None && now >= Due && VerifyUntil == 0)
            {
                if (AllowSilent || recent) return Work.Connect;
                Cancel();
                return Work.Check;
            }
            return now >= NextRead ? Work.Check : Work.None;
        }

        // A partial link is a different case from a headset that is away or in its case.
        public void CheckMedia(bool linked, bool keepMedia, long now)
        {
            if (!linked || Current == State.Ready)
            {
                repairAttempted = false;
                if (Pending == Reason.Repair) Cancel();
                return;
            }
            if (!keepMedia || !Enabled || Locked || Current != State.Offline || VerifyUntil != 0 || repairAttempted) return;
            if (Pending == Reason.None || Pending == Reason.Dropped || Pending == Reason.Startup ||
                Pending == Reason.Enable || Pending == Reason.Resume || Pending == Reason.Return)
                Trigger(Reason.Repair, now);
        }

        public void Observe(State value, long now)
        {
            State prior = Current;
            Current = value;
            NextRead = now + (VerifyUntil != 0 ? 450 : 30000);
            if (value == State.Ready)
            {
                nextDrop = 0;
                // A read just after resume can still report the state from before suspend.
                if (Pending == Reason.None || Pending == Reason.Retry || Pending == Reason.Dropped || Pending == Reason.Repair || now >= Due)
                    Cancel();
                NextRead = now + 30000;
                return;
            }
            if (VerifyUntil != 0 && now >= VerifyUntil)
            {
                VerifyUntil = 0;
                Failed(now);
            }
            if (value == State.Offline && prior != State.Offline)
                Trigger(Reason.Dropped, now);
        }

        public void Sent(long now)
        {
            if (LastReason == Reason.Repair) repairAttempted = true;
            lastAttempt = now;
            Pending = Reason.None;
            Due = Never;
            VerifyUntil = now + 14000;
            NextRead = now + 300;
        }

        public void Failed(long now)
        {
            if (LastReason == Reason.Repair) repairAttempted = true;
            Pending = Reason.None;
            Due = Never;
            VerifyUntil = 0;
            if (Enabled && !Locked && LastReason != Reason.Manual && Failures < Backoff.Length)
            {
                Pending = Reason.Retry;
                Due = now + Backoff[Failures];
            }
            else if (Current == State.Offline)
            {
                // Driver state can flicker between missing and unplugged while the headset is away.
                nextDrop = now + Period;
            }
            Failures++;
        }
    }
}
