namespace FreeClip
{
    sealed class Handoff
    {
        const long Silence = 15000, ChimeSilence = 5000;
        long quietSince = -1, lastSample = -1, lastSound = -1, firstSound = -1;
        long keepUntil, releaseAfter;
        bool requested, shortBurst;
        public bool Start, Yield, Demand;

        public void Manual(long now)
        {
            Yield = false;
            keepUntil = now + 60000;
            quietSince = -1;
        }

        public void Released(long now)
        {
            Yield = false;
            releaseAfter = now + 45000;
            quietSince = -1;
        }

        public void RecheckPlayback()
        {
            requested = Demand = false;
            firstSound = lastSound = -1;
        }

        public bool Recent(long now)
        {
            return lastSound >= 0 && now - lastSound <= 1300;
        }

        public void Observe(Usage usage, long now)
        {
            Start = Yield = Demand = false;
            if (lastSample < 0 || now - lastSample > 2000 || usage == null)
            {
                quietSince = -1;
                RecheckPlayback();
            }
            lastSample = now;
            if (usage == null) return;

            if (!Recent(now)) RecheckPlayback();
            if (usage.Target) requested = false;
            if (usage.Sound || usage.Call)
            {
                if (firstSound < 0) firstSound = now;
                lastSound = now;
                shortBurst = !usage.Call && now - firstSound < 1200;
                if (!usage.Target && !requested)
                {
                    Start = requested = true;
                    releaseAfter = 0;
                }
            }
            Demand = Recent(now);
            // An idle endpoint can stay paired for instant dual-device switching.
            // Only intervene when a running, silent render session is holding it.
            if (usage.Mic || usage.Sound || usage.Call || !usage.Target || !usage.Stream)
            {
                quietSince = -1;
                return;
            }
            if (quietSince < 0) quietSince = now;
            Yield = now - quietSince >= (shortBurst ? ChimeSilence : Silence) &&
                now >= keepUntil && now >= releaseAfter;
        }
    }
}
