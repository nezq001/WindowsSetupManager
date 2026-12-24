using System;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class ServiceUpgradeLab
{
    private static readonly string[] Names={"Fax","MapsBroker","RetailDemo","WMPNetworkSvc","XblAuthManager","XblGameSave","XboxNetApiSvc"};

    private static void Require(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException(message);
    }

    private static ServiceEntry Fixture(string name,string marker,string binary)
    {
        var entry=ServiceManager.List().Single(e=>e.Name==name);
        Require(entry.Supported && entry.DisplayName==marker && entry.Configuration.DisplayName==marker &&
            entry.Configuration.BinaryPath==binary && entry.Configuration.ServiceType==0x10 &&
            entry.Dependents.Length==0 && entry.Configuration.Dependencies.Length==0,"Unexpected fixture identity.");
        return entry;
    }

    public static int Main(string[] args)
    {
        const string prefix="Winquora CI fixture ";
        Guid markerId;
        if(args.Length!=5 || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" || !ServiceManager.Administrator ||
            !Names.Contains(args[0]) || !args[1].StartsWith(prefix,StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[1].Substring(prefix.Length),"N",out markerId) ||
            Path.GetFileName(args[2])!="ServiceFixture.exe" || (args[4]!="11" && args[4]!="15"))return 2;
        string name=args[0],marker=args[1],binary="\""+args[2]+"\" "+name,phase=args[3];
        var entry=Fixture(name,marker,binary);
#if OLD11 || OLD15
        Require(entry.Configuration.Mode==ServiceStartupMode.Manual && entry.State=="Stopped" && entry.Backup==null,"Expected original service state.");
        if(phase=="startup-apply"){
            ServiceManager.Apply(entry.Configuration,ServiceStartupMode.Disabled,true);
            entry=Fixture(name,marker,binary);
            Require(entry.Configuration.Mode==ServiceStartupMode.Disabled && entry.Backup!=null,"Startup journal missing.");
        }
#if OLD15
        else if(phase=="runtime-apply"){
            Require(entry.RuntimeBackup==null,"Unexpected runtime backup.");
            ServiceRuntimeManager.Apply(entry.Configuration,entry.RuntimeObservation,ServiceRuntimeState.Running,true);
            entry=Fixture(name,marker,binary);
            Require(entry.State=="Running" && entry.RuntimeBackup!=null,"Runtime journal missing.");
        }
#endif
        else return 2;
#else
        var review=ServiceRecoveryReview.Read(name,CancellationToken.None);
        if(phase=="runtime-restore" && args[4]=="15"){
            Require(review.Runtime.Status==ServiceRecoveryReviewStatus.ReverseReviewable && !review.Runtime.CreatedUtc.HasValue &&
                entry.State=="Running" && entry.RuntimeBackup!=null,"Legacy runtime target not verified.");
            ServiceRuntimeManager.Restore(entry.RuntimeBackup,entry.Configuration,entry.RuntimeObservation,ServiceRestoreIntent.ReverseVerifiedTarget,true);
        }else{
            bool legacy=args[4]=="11";
            Require(entry.Backup!=null && entry.Backup.Original.Mode==ServiceStartupMode.Manual && entry.State=="Stopped" &&
                !review.Startup.CreatedUtc.HasValue && review.Startup.JournalVersion==(legacy?1:2),"Unexpected legacy startup record.");
            if(phase=="refuse" && legacy){
                Require(review.Startup.Status==ServiceRecoveryReviewStatus.Unverified && entry.Configuration.Mode==ServiceStartupMode.Disabled,"Expected unverified target.");
                bool refused=false;
                try{ServiceManager.Restore(entry.Backup,entry.Configuration,ServiceRestoreIntent.ReverseVerifiedTarget,true);}
                catch(InvalidOperationException){refused=true;}
                var after=Fixture(name,marker,binary);
                Require(refused && after.Configuration.Mode==ServiceStartupMode.Disabled && after.State=="Stopped" &&
                    after.Backup.Id==entry.Backup.Id && !after.Backup.RestorePending,"Unverified reversal affected service or journal.");
            }else if(phase=="finalize" && legacy){
                Require(review.Startup.Status==ServiceRecoveryReviewStatus.FinalizeReviewable,"Expected original state for finalization.");
                ServiceManager.Restore(entry.Backup,entry.Configuration,ServiceRestoreIntent.FinalizeOriginal,true);
            }else if(phase=="startup-restore" && !legacy){
                Require(review.Startup.Status==ServiceRecoveryReviewStatus.ReverseReviewable && review.Startup.VerifiedTarget &&
                    entry.Configuration.Mode==ServiceStartupMode.Disabled,"Expected verified startup target.");
                ServiceManager.Restore(entry.Backup,entry.Configuration,ServiceRestoreIntent.ReverseVerifiedTarget,true);
            }else return 2;
        }
        if(phase!="refuse"){
            entry=Fixture(name,marker,binary);
            Require(entry.Configuration.Mode==ServiceStartupMode.Manual && entry.State=="Stopped" && entry.Backup==null &&
                entry.RuntimeBackup==null,"Original state and journal finalization required.");
        }
#endif
        Console.WriteLine("PASS alpha."+args[4]+" "+phase);
        return 0;
    }
}
