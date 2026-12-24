using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Wsm;

internal static class ComponentHealthDiagnosticsTests
{
    private sealed class Fake : IComponentHealthApi
    {
        internal readonly List<string> Calls=new List<string>();
        internal int Init,OpenCode,CheckCode,CloseCode,ShutdownCode,Health;
        internal bool Scan;
        internal Action<CancellationToken> DuringCheck;
        internal Action DuringInitialize;
        internal bool ThrowClose,ThrowCheck;
        public int Initialize(){Calls.Add("init");if(DuringInitialize!=null)DuringInitialize();return Init;}
        public int Open(out uint session){Calls.Add("open");session=42;return OpenCode;}
        public int Check(uint session,bool scan,CancellationToken cancellation,Action<uint,uint> progress,out int health)
        {
            if(session!=42)throw new InvalidOperationException("Wrong session.");
            Calls.Add("check");Scan=scan;health=Health;
            progress(0,0);progress(5,4);progress(2,4);
            if(DuringCheck!=null)DuringCheck(cancellation);
            if(ThrowCheck)throw new IOException("Fake check interruption.");
            return CheckCode;
        }
        public int Close(uint session){Calls.Add("close");if(ThrowClose)throw new IOException("Fake close interruption.");return CloseCode;}
        public int Shutdown(){Calls.Add("shutdown");return ShutdownCode;}
        public void Dispose(){Calls.Add("dispose");}
    }
    private static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidOperationException(name);
        Console.WriteLine("PASS component health: "+name);
    }
    private static ComponentHealthResult Run(Fake fake,ComponentHealthMode mode=ComponentHealthMode.FlagsOnly,
        CancellationToken cancellation=default(CancellationToken),Action<ComponentHealthProgress> progress=null)
    {
        return ComponentHealthDiagnostics.ReadCore(mode,()=>true,()=>fake,cancellation,progress);
    }
    private static string Calls(Fake fake){return String.Join(",",fake.Calls);}
    internal static void Run()
    {
        var fake=new Fake();int reports=0;
        var result=Run(fake,progress:progress=>{reports++;Check(progress.Current==2&&progress.Total==4&&progress.Percent==50,"validated progress");});
        Check(result.Status==ComponentHealthStatus.Completed&&result.Health==ComponentHealthState.Healthy&&result.Stage==ComponentHealthStage.Complete&&
            Calls(fake)=="init,open,check,close,shutdown,dispose"&&!fake.Scan&&reports==1,"flags-only lifecycle and healthy state");
        Check(ComponentHealthDiagnostics.Report(result,true).Contains("recorded corruption flag")&&
            ComponentHealthDiagnostics.Report(result,false).Contains("признаке повреждения"),"flags-only report avoids full-scan claim");
        fake=new Fake{Health=1};result=Run(fake,ComponentHealthMode.FullScan);
        Check(fake.Scan&&result.Health==ComponentHealthState.Repairable&&result.Status==ComponentHealthStatus.Completed,"full scan selects ScanImage true");
        fake=new Fake{Health=2};Check(Run(fake).Health==ComponentHealthState.NonRepairable,"nonrepairable state");
        fake=new Fake{Health=3};result=Run(fake);
        Check(result.Status==ComponentHealthStatus.InvalidHealthState&&!result.Health.HasValue,"unknown enumeration rejected");
        fake=new Fake{Health=0,CheckCode=1};result=Run(fake);
        Check(result.Status==ComponentHealthStatus.Failed&&!result.Health.HasValue&&result.CheckHResult==1,"only S_OK establishes health");
        fake=new Fake{Init=unchecked((int)0x80070005)};result=Run(fake);
        Check(result.Stage==ComponentHealthStage.Initialize&&result.Status==ComponentHealthStatus.Failed&&Calls(fake)=="init,dispose","failed init never opens or shuts down unowned session");
        fake=new Fake{OpenCode=unchecked((int)0x80070005)};result=Run(fake);
        Check(result.Stage==ComponentHealthStage.OpenSession&&result.Status==ComponentHealthStatus.Failed&&Calls(fake)=="init,open,shutdown,dispose","failed open shuts down initialized API");
        fake=new Fake{ThrowCheck=true};result=Run(fake);
        Check(result.Stage==ComponentHealthStage.Check&&result.Status==ComponentHealthStatus.Failed&&!result.Health.HasValue&&
            Calls(fake)=="init,open,check,close,shutdown,dispose","check exception cleans up session");
        fake=new Fake{CloseCode=5,ShutdownCode=6};result=Run(fake);
        Check(result.Status==ComponentHealthStatus.CleanupFailed&&result.Stage==ComponentHealthStage.CloseSession&&result.Health==ComponentHealthState.Healthy&&
            result.CloseHResult==5&&result.ShutdownHResult==6,"cleanup failures preserve actual check observation and stage codes");
        fake=new Fake{ThrowClose=true};result=Run(fake);
        Check(result.Status==ComponentHealthStatus.CleanupFailed&&Calls(fake)=="init,open,check,close,shutdown,dispose","shutdown attempted even if close throws");
        int factoryCalls=0;
        result=ComponentHealthDiagnostics.ReadCore(ComponentHealthMode.FlagsOnly,()=>false,()=>{factoryCalls++;return fake;},CancellationToken.None,null);
        Check(result.Status==ComponentHealthStatus.AdministratorRequired&&factoryCalls==0,"nonadmin does not load API");
        using(var cancellation=new CancellationTokenSource()){
            cancellation.Cancel();
            result=ComponentHealthDiagnostics.ReadCore(ComponentHealthMode.FlagsOnly,()=>true,()=>{factoryCalls++;return fake;},cancellation.Token,null);
            Check(result.Status==ComponentHealthStatus.Cancelled&&factoryCalls==0,"pre-cancel avoids load");
        }
        using(var cancellation=new CancellationTokenSource()){
            fake=new Fake{DuringInitialize=()=>cancellation.Cancel()};
            result=Run(fake,cancellation:cancellation.Token);
            Check(result.Status==ComponentHealthStatus.Cancelled&&Calls(fake)=="init,shutdown,dispose","cancel between initialization and open");
        }
        using(var cancellation=new CancellationTokenSource()){
            fake=new Fake{CheckCode=unchecked((int)0x800704C7),DuringCheck=token=>cancellation.Cancel()};
            result=Run(fake,cancellation:cancellation.Token);
            Check(result.Status==ComponentHealthStatus.Cancelled&&result.CancellationRequested&&!result.Health.HasValue&&
                Calls(fake)=="init,open,check,close,shutdown,dispose","native cancel HRESULT remains unknown health and cleans up");
        }
        using(var cancellation=new CancellationTokenSource()){
            fake=new Fake{Health=1,DuringCheck=token=>cancellation.Cancel()};
            result=Run(fake,cancellation:cancellation.Token);
            Check(result.Status==ComponentHealthStatus.Completed&&result.CancellationRequested&&result.Health==ComponentHealthState.Repairable,
                "S_OK retained despite late cancellation");
        }
        using(var cancellation=new CancellationTokenSource()){
            fake=new Fake{CheckCode=5,DuringCheck=token=>cancellation.Cancel()};
            result=Run(fake,cancellation:cancellation.Token);
            Check(result.Status==ComponentHealthStatus.Failed&&result.CancellationRequested&&!result.Health.HasValue,
                "other failure remains failed despite cancel request");
        }
        var concurrent=new Fake();ComponentHealthResult busy=null;
        fake=new Fake{DuringCheck=token=>busy=Run(concurrent)};
        result=Run(fake);
        Check(busy.Status==ComponentHealthStatus.Busy&&concurrent.Calls.Count==0&&result.Status==ComponentHealthStatus.Completed,"one active process operation");
        fake=new Fake();result=Run(fake,progress:progress=>{throw new IOException("UI callback failure.");});
        Check(result.Status==ComponentHealthStatus.Completed,"callback exceptions cannot cross API");
        result=ComponentHealthDiagnostics.ReadCore(ComponentHealthMode.FlagsOnly,()=>true,()=>{throw new IOException("Load failed");},CancellationToken.None,null);
        Check(result.Status==ComponentHealthStatus.Unavailable&&result.Stage==ComponentHealthStage.LoadLibrary,"library load failure distinct");
        Check(NativeComponentHealthApi.OnlineImage=="DISM_{53BFAE52-B167-4E2F-A258-0A37B57FF845}","fixed online image identifier");
    }
}
