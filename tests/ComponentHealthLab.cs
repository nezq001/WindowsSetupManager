using System;
using System.Threading;
using Wsm;

internal static class ComponentHealthLab
{
    private static void Check(bool ok,string label)
    {
        if(!ok)throw new InvalidOperationException(label);
        Console.WriteLine("PASS hosted component health: "+label);
    }
    public static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||args.Length!=0||
            !ComponentHealthDiagnostics.Administrator)return 2;
        foreach(var mode in new[]{ComponentHealthMode.FlagsOnly,ComponentHealthMode.FullScan}){
            int progress=0;
            using(var cancellation=new CancellationTokenSource(TimeSpan.FromMinutes(10))){
                var result=ComponentHealthDiagnostics.Read(mode,cancellation.Token,p=>{
                    if(p.Total==0||p.Current>p.Total)throw new InvalidOperationException("Invalid progress");
                    Interlocked.Increment(ref progress);
                });
                Console.WriteLine("Component health {0}: status={1}, stage={2}, health={3}, progress callbacks={4}, elapsed={5}s",
                    mode,result.Status,result.Stage,result.Health,progress,(int)result.Elapsed.TotalSeconds);
                Console.WriteLine("HRESULT initialize={0}, open={1}, check={2}, close={3}, shutdown={4}",
                    result.InitializeHResult,result.OpenHResult,result.CheckHResult,result.CloseHResult,result.ShutdownHResult);
                if(result.Status!=ComponentHealthStatus.Completed)Console.WriteLine(ComponentHealthDiagnostics.Report(result,true));
                Check(result.Status==ComponentHealthStatus.Completed&&result.Health.HasValue&&
                    result.InitializeHResult==0&&result.OpenHResult==0&&result.CheckHResult==0&&result.CloseHResult==0&&result.ShutdownHResult==0,
                    mode+" native online DISM check and clean lifecycle");
            }
        }
        return 0;
    }
}
