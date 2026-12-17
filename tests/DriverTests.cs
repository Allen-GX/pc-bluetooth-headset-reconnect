using System;
using System.Collections.Generic;
using System.Threading;
namespace FreeClip
{
    static class Bluetooth
    {
        public static bool? link;
        public static bool? Connected(ulong address){ if(address!=0x1122334455UL) throw new Exception(); return link; }
    }
    static class Session
    {
        public static bool locked;
        public static bool Unlocked(){ return !locked; }
    }
    class Output
    {
        public const int Active=1, Disabled=2, Missing=4, Unplugged=8;
        public int State;
        public string Id;
        public bool? Default = null;
    }
    enum DriverAction { Reconnect, Release }
    class Usage { public bool Mic, Sound, Call, Stream; }
    static class Audio
    {
        public static int state, mic, calls, reads, hr;
        public static bool recover, relock;
        public static string log;
        public static Usage usage;
        public static Usage ReadUsage(Guid target, Action<string> trace=null, bool knownOffline=false){return usage;}
        public static void Reset()
        {
            Bluetooth.link=false;
            usage=new Usage {Sound=true};
            state=mic=8;
            calls=reads=hr=0;
            log="";
            recover=relock=Session.locked=false;
        }
        public static List<Output> Find(Guid id,bool capture=false)
        {
            if (id!=Guid.Parse("00000000-0000-0000-0000-000000000001")) throw new Exception();
            ++reads;
            if (reads==2 && recover) state=1;
            if (reads==2 && relock) Session.locked=true;
            return new List<Output>{new Output {State=capture?mic:state, Id=capture?"M":"P"}};
        }
        public static int Visit(Guid target, Output output, bool request, Action<string> trace, CancellationToken cancel, DriverAction action=DriverAction.Reconnect, Func<bool> stillAway=null)
        {
            if (stillAway != null && (action != DriverAction.Release || !stillAway())) return 1;
            if (request) { calls++; log+= action==DriverAction.Release ? output.Id.ToLowerInvariant() : output.Id; }
            return hr;
        }
    }
    class DriverTests
    {
        static Headset headset=new Headset(new Guid("00000000-0000-0000-0000-000000000001"),0x1122334455UL);
        static void Test(string scenario, string profiles,bool request,bool send=true)
        {
            Snapshot result=headset.Check(send,CancellationToken.None);
            if(result.Requested!=request || profiles!=Audio.log || Audio.calls!=profiles.Length)
                throw new Exception(scenario+" "+result.Error);
            Console.WriteLine("OK "+scenario+" requests="+Audio.calls+" "+Audio.log);
            Audio.Reset();
        }
        static void Main()
        {
            Audio.Reset();
            Session.locked=true;
            Audio.state=Audio.mic=1;
            Bluetooth.link=true;
            Audio.usage.Sound=false;
            Func<bool> away=()=>Session.locked;
            if (headset.Yield(CancellationToken.None).Yielded) throw new Exception("desktop yield while locked");
            if (!headset.ReleaseAway(CancellationToken.None,away,false).Yielded || Audio.log!="mp") throw new Exception("lock release");
            Console.WriteLine("OK locked release both even with no running streams");
            Audio.log="";
            if (!headset.ReleaseAway(CancellationToken.None,away,true).ActiveProfiles || Audio.log!="") throw new Exception("verification");
            Audio.usage.Mic=true;
            if (!headset.ReleaseAway(CancellationToken.None,away,false).Skipped || Audio.log!="") throw new Exception("mic protection");
            Audio.usage.Mic=false;
            Audio.usage.Call=true;
            if (!headset.ReleaseAway(CancellationToken.None,away,false).Skipped || Audio.log!="") throw new Exception("Feishu protection");
            Audio.usage.Call=false;
            Console.WriteLine("OK verification and microphone guards");
            Audio.state=8;
            if (!headset.ReleaseAway(CancellationToken.None,away,false).Yielded || Audio.log!="m") throw new Exception("hands free only");
            Console.WriteLine("OK hands-free only release");
            Audio.state=1;
            Audio.log="";
            if (headset.ReleaseAway(CancellationToken.None,()=>false,false).Yielded || Audio.log!="") throw new Exception("returned");
            if (!headset.ReleaseAway(CancellationToken.None,()=>Audio.log=="",false).Yielded || Audio.log!="m") throw new Exception("race");
            Console.WriteLine("OK return prevents further driver sends");
            Audio.log="";
            Bluetooth.link=null;
            if (headset.ReleaseAway(CancellationToken.None,away,false).Yielded || Audio.log!="") throw new Exception("unknown link");
            Bluetooth.link=false;
            if (headset.ReleaseAway(CancellationToken.None,away,false).Yielded || Audio.log!="") throw new Exception("no link");
            Console.WriteLine("OK no actions without verified link");
            var scheduler = new Scheduler(true, true, 0);
            scheduler.SetLocked(true,1000);
            scheduler.SetLocked(false,6000);
            Audio.Reset();
            Audio.usage.Sound=false;
            scheduler.Observe(headset.Check(false,CancellationToken.None).State,6100);
            if (scheduler.Next(6999,false)==Work.Connect || Audio.calls!=0) throw new Exception("too early");
            var action = scheduler.Next(7000,false);
            var result = headset.Check(action==Work.Connect,CancellationToken.None,scheduler.AllowSilent,false);
            if (!result.Requested || Audio.log!="PM") throw new Exception("silent unlock failed");
            scheduler.Sent(7050);
            if (scheduler.Next(7100,false)==Work.Connect || scheduler.AllowSilent) throw new Exception("duplicate unlock");
            Console.WriteLine("OK silent unlock sends one reconnect at +1s, not before");
            Audio.Reset();
            Audio.state=1;
            Bluetooth.link=true;
            Audio.usage.Sound=false;
            scheduler.SetLocked(true,12000);
            scheduler.SetLocked(false,13000);
            action=scheduler.Next(14000,false);
            result=headset.Check(action==Work.Connect,CancellationToken.None,scheduler.AllowSilent,false);
            if (action!=Work.Connect || result.State!=State.Ready || Audio.calls!=0) throw new Exception("ready at unlock");
            Console.WriteLine("OK active headset skipped on silent unlock");
            Audio.Reset();
            Audio.usage.Sound=false;
            if (!headset.Check(true,CancellationToken.None,true,false,true).Skipped || Audio.calls!=0) throw new Exception("lost link before repair");
            Bluetooth.link=true;
            Audio.mic=1;
            if (!headset.Check(true,CancellationToken.None,true,false,true).Requested || Audio.log!="P") throw new Exception("repair");
            Console.WriteLine("OK silent repair only restores stereo on a live link");
            Audio.Reset();
            Audio.usage.Sound=false;
            Test("no reconnect while silent","",false);
            Audio.usage.Sound=false;
            Bluetooth.link=true;
            Test("phone handover leaves link up","",false);
            Audio.usage.Sound=false;
            if (!headset.Check(true,CancellationToken.None,true).Requested) throw new Exception("manual");
            Audio.Reset();
            Audio.state=Audio.mic=1;
            Bluetooth.link=true;
            if (headset.Yield(CancellationToken.None).Yielded) throw new Exception("playing");
            Audio.usage.Sound=false;
            Audio.usage.Mic=true;
            if (headset.Yield(CancellationToken.None).Yielded) throw new Exception("mic in use");
            Audio.usage.Mic=false;
            if (headset.Yield(CancellationToken.None).Yielded) throw new Exception("no stream");
            Audio.usage.Stream=true;
            Audio.usage.Call=true;
            if (headset.Yield(CancellationToken.None).Yielded) throw new Exception("call");
            Audio.usage.Call=false;
            if (!headset.Yield(CancellationToken.None).Yielded || Audio.log!="p") throw new Exception("release");
            Console.WriteLine("OK manual override, active audio/mic guards, media-only release");
            Audio.Reset();
            Audio.usage.Sound=false;
            Audio.mic=1;
            Bluetooth.link=true;
            if (!headset.Check(true,CancellationToken.None,false,true).Requested || Audio.log!="P") throw new Exception("alert");
            Console.WriteLine("OK short alert ended, reconnect render only");
            Audio.Reset();
            Audio.usage.Sound=false;
            Audio.usage.Call=true;
            Test("meeting microphone only","PM",true);
            Audio.Reset();
            Test("read only","",false,false);
            Bluetooth.link=null;
            Test("unknown Bluetooth","",false);
            Audio.state=1;
            Test("active audio","",false);
            Audio.state=2;
            Test("disabled audio","",false);
            Session.locked=true;
            Test("lock","",false);
            Audio.relock=true;
            Test("relock","",false);
            Audio.recover=true;
            Test("recovered while checking","",false);
            Audio.hr=unchecked((int)0x80004005);
            Test("driver rejects","P",false);
            Audio.mic=1;
            Test("mic already active","P",true);
            Audio.mic=2;
            Test("mic disabled","P",true);
            Test("both unplugged","PM",true);
            Bluetooth.link=true;
            Test("Bluetooth but no sound","PM",true);
            var token=new CancellationToken(true);
            try {headset.Check(true,token);throw new Exception("Did not cancel");}
            catch(OperationCanceledException){Console.WriteLine("OK pause cancels");}
        }
    }
}
