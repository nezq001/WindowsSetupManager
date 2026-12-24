using System;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class RecoveryOverviewTests
{
    private const string Secret="RECOVERY_FIXTURE_SECRET";
    private const string OriginalPath=@"C:\Owner\Private\FileToRestore.txt";
    private const string ArchivePath=@"D:\Owner\Private\archive.gz";
    private const string RemotePath=@"\\server\Share\Private\archive.gz";
    private const string StartupCommand=@"C:\Owner\Private\program.exe --token="+Secret;
    private static void Check(bool result,string name)
    {
        if(!result)throw new InvalidOperationException(name);
        Console.WriteLine("PASS recovery overview: "+name);
    }

    private static DriverJournalRecord Driver(string status,bool review)
    {
        return new DriverJournalRecord{Id=Guid.NewGuid(),Status=status,RollbackAvailable=review,BackupId=Guid.NewGuid(),
            CreatedUtc="2026-01-01T00:00:00Z",Error=Secret,ObservationError=OriginalPath,
            Selection=new DriverCandidate{Name="Owner device "+Secret,Instance="PCI\\OWNER_INSTANCE_"+Secret,
                CurrentInf="oem1.inf",Inf="oem2.inf"}};
    }
    private static StartupEntry Startup(string state,bool backedUp=true)
    {
        return new StartupEntry{Name=OriginalPath+" "+Secret,Command=StartupCommand,Kind="String",
            State=state,Supported=true,BackupId=backedUp?(Guid?)Guid.NewGuid():null};
    }
    private static StartupFolderEntry FolderShortcut(StartupFolderState state,bool canRestore=true,bool recorded=true)
    {
        return new StartupFolderEntry{Name="Owner shortcut "+Secret,Path=OriginalPath,BackupPath=ArchivePath,
            State=state,CanRestore=canRestore,BackupId=recorded?Guid.NewGuid().ToString("N"):null,JournalVerified=recorded,
            RecordedUtc=recorded?(DateTime?)new DateTime(2026,1,3,4,5,6,DateTimeKind.Utc):null};
    }
    private static ServiceSnapshot Configuration(string name,ServiceStartupMode mode)
    {
        return new ServiceSnapshot{Name=name,DisplayName=name,BinaryPath=OriginalPath,Account=Secret,
            ServiceType=0x20,Mode=mode,ErrorControl=1,LoadGroup="",Dependencies=new string[0]};
    }
    private static ServiceEntry StartupService(string name,string observation)
    {
        var original=Configuration(name,ServiceStartupMode.Manual);
        var current=original.WithMode(observation=="Original"?ServiceStartupMode.Manual:ServiceStartupMode.Disabled);
        if(observation=="Conflict")current.Account="Changed";
        return new ServiceEntry{Name=name,DisplayName=name,State="Stopped",Supported=true,Dependents=new string[0],
            Configuration=current,Backup=new ServiceBackup{Version=observation=="Unverified"?1:2,Id=Guid.NewGuid().ToString("N"),Original=original,
                Target=ServiceStartupMode.Disabled,VerifiedTarget=observation!="Unverified"}};
    }
    private static ServiceRuntimeObservation Running()
    {
        return new ServiceRuntimeObservation{State=ServiceRuntimeState.Running,CanStop=true,ProcessId=42,ProcessCreationFileTime=1234};
    }
    private static ServiceEntry RuntimeService(string name,string observation)
    {
        var config=Configuration(name,ServiceStartupMode.Manual);
        config.ServiceType=0x10;
        var stopped=new ServiceRuntimeObservation{State=ServiceRuntimeState.Stopped};
        var running=Running();
        var backup=new ServiceRuntimeBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Configuration=config,Original=stopped,
            Target=ServiceRuntimeState.Running,VerifiedTarget=observation=="Unverified"?null:running};
        var current=observation=="Original"?stopped:observation=="Pending"?
            new ServiceRuntimeObservation{State=ServiceRuntimeState.StartPending}:Running();
        if(observation=="Conflict")current.ProcessCreationFileTime=4321;
        return new ServiceEntry{Name=name,DisplayName=name,State=current.State.ToString(),Supported=true,Dependents=new string[0],
            Configuration=config,RuntimeObservation=current,RuntimeBackup=backup,
            RuntimeUnavailable=observation=="Blocked"?Secret:null};
    }
    private static StorageCleanupHistoryItem Storage(string state,bool canRestore,bool canReview,bool archive)
    {
        return new StorageCleanupHistoryItem{ItemId=Guid.NewGuid().ToString("N"),SessionId=Guid.NewGuid().ToString("N"),
            State=state,CanRestore=canRestore,CanReviewRelease=canReview,ArchivePresent=archive,
            Path=OriginalPath,BackupPath=ArchivePath,Message=Secret,Hash=Secret,BackupHash=Secret,
            CreatedUtc=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc)};
    }
    private static RecoveryOverviewProviders Empty()
    {
        return new RecoveryOverviewProviders{ProfileKeys=()=>new string[0],ProfileHistory=()=>"No changes recorded.",
            Drivers=()=>new DriverJournalRecord[0],Startup=()=>new StartupEntry[0],Services=token=>new ServiceEntry[0],
            Storage=()=>new StorageCleanupHistoryItem[0]};
    }
    private static RecoveryOverviewSection Section(RecoveryOverviewSnapshot snapshot,RecoveryModule module)
    {
        return snapshot.Sections.Single(section=>section.Module==module);
    }

    internal static void Run()
    {
        var providers=Empty();
        var profileKeys=new[]{"extensions","power-balanced"};
        providers.ProfileKeys=()=>profileKeys;
        providers.ProfileHistory=()=>"Profile transcript "+OriginalPath+" "+Secret;
        var driver=Driver("Installed",true);
        providers.Drivers=()=>new[]{driver,Driver("RolledBack",false),Driver("Drift",true),Driver("PendingRestart",false),
            Driver("Missing",false),Driver("Superseded",false),Driver("DeviceProblem",true),Driver("Unavailable",false)};
        var startup=Startup("Disabled");
        providers.Startup=()=>new[]{startup,Startup("AlreadyRegistered"),Startup("Conflict"),Startup("Registered",false)};
        providers.Services=token=>new[]{
            StartupService("MapsBroker","Changed"),StartupService("Fax","Original"),StartupService("RetailDemo","Conflict"),
            RuntimeService("WMPNetworkSvc","Changed"),RuntimeService("XblAuthManager","Unverified"),
            RuntimeService("XblGameSave","Pending"),new ServiceEntry{Name="XboxNetApiSvc",Error=Secret}};
        var restored=Storage("Restored",false,true,true);
        var removed=Storage("Removed",true,false,true);
        var orphan=Storage("Uncertain",false,false,true);orphan.SessionId=null;orphan.Path=RemotePath;
        orphan.BackupPath=@"C:\Owner\Private\file:alternate";
        providers.Storage=()=>new[]{removed,Storage("Conflict",true,false,true),restored,
            Storage("ReleasePending",false,true,true),Storage("BackupUnavailable",false,false,false),
            orphan,Storage("Released",false,false,false),Storage("Restored",false,false,true),
            Storage("Uncertain",true,false,true)};

        var snapshot=RecoveryOverview.Read(providers,CancellationToken.None);
        Check(snapshot.Sections.Length==5&&snapshot.Sections.Select(s=>s.Module).Distinct().Count()==5,
            "all five journal providers queried");
        var profiles=Section(snapshot,RecoveryModule.Profiles);
        Check(profiles.Items.Count(i=>i.Status==RecoveryStatus.Candidate&&i.Recorded)==2&&
            profiles.Items.Count(i=>i.Status==RecoveryStatus.Recorded&&!i.Recorded)==1,
            "profile candidates are distinct from aggregate history presence");
        Check(profiles.Items.All(i=>i.Status!=RecoveryStatus.RollbackReview),"profile current values are not claimed verified");
        var drivers=Section(snapshot,RecoveryModule.Drivers);
        Check(drivers.Items.Count(i=>i.Status==RecoveryStatus.RollbackReview)==2&&
            drivers.Items.Count(i=>i.Status==RecoveryStatus.Completed)==1&&
            drivers.Items.Count(i=>i.Status==RecoveryStatus.Conflict)==1&&
            drivers.Items.Count(i=>i.Status==RecoveryStatus.Unavailable)==2&&
            drivers.Items.Count(i=>i.Status==RecoveryStatus.Unresolved)==1&&
            drivers.Items.Count(i=>i.Status==RecoveryStatus.Recorded)==1,
            "driver reviewable, completed, conflict, pending and unavailable status mapping");
        var startups=Section(snapshot,RecoveryModule.Startup);
        Check(startups.Items.Length==3&&startups.Items.Count(i=>i.Status==RecoveryStatus.RollbackReview)==1&&
            startups.Items.Count(i=>i.Status==RecoveryStatus.FinalizeReview)==1&&startups.Items.Count(i=>i.Status==RecoveryStatus.Conflict)==1,
            "only backed-up startup registrations enter the recovery overview");
        var folderDisabled=FolderShortcut(StartupFolderState.Disabled);
        var folderProviders=Empty();folderProviders.Startup=()=>new[]{startup};
        folderProviders.StartupFolder=token=>new StartupFolderSnapshot{IsAvailable=true,Entries=new[]{folderDisabled,
            FolderShortcut(StartupFolderState.Prepared,false),FolderShortcut(StartupFolderState.RestorePending),
            FolderShortcut(StartupFolderState.Restored,false),FolderShortcut(StartupFolderState.Conflict,false),
            FolderShortcut(StartupFolderState.Unavailable,false,false),FolderShortcut(StartupFolderState.Registered,false,false)}};
        var combined=RecoveryOverview.Read(folderProviders,CancellationToken.None);
        var combinedStartup=Section(combined,RecoveryModule.Startup);
        Check(combined.Sections.Length==5&&combinedStartup.Items.Length==6&&combinedStartup.Issues.Length==1&&
            combinedStartup.Items.Count(i=>i.Status==RecoveryStatus.RollbackReview)==2&&combinedStartup.Items.Count(i=>i.Status==RecoveryStatus.Completed)==1&&
            combinedStartup.Items.Any(i=>i.Status==RecoveryStatus.FinalizeReview)&&combinedStartup.Items.Any(i=>i.Status==RecoveryStatus.Conflict)&&
            combinedStartup.Items.Any(i=>i.Status==RecoveryStatus.Unresolved),"independent shortcut journal states join the startup recovery section without counting unrecorded files");
        Check(combinedStartup.Items.Single(i=>i.Identifier==Guid.Parse(folderDisabled.BackupId).ToString("D")).RecordedUtc==folderDisabled.RecordedUtc,
            "startup folder journal creation timestamp preserved");
        Check(!RecoveryOverview.Report(combined,true,false).Contains(Secret)&&!RecoveryOverview.Report(combined,true,false).Contains(OriginalPath)&&
            RecoveryOverview.Report(combined,true,true).Contains(OriginalPath),"startup folder paths require explicit report inclusion");
        folderProviders.StartupFolder=token=>{throw new IOException(Secret);};
        var folderFailed=Section(RecoveryOverview.Read(folderProviders,CancellationToken.None),RecoveryModule.Startup);
        Check(folderFailed.Issues.Length==1&&folderFailed.Items.Length==1,"unavailable Startup folder journal retains independent Run backup");
        folderProviders.Startup=()=>{throw new IOException(Secret);};
        folderProviders.StartupFolder=token=>new StartupFolderSnapshot{IsAvailable=true,Entries=new[]{folderDisabled}};
        var runFailed=Section(RecoveryOverview.Read(folderProviders,CancellationToken.None),RecoveryModule.Startup);
        Check(runFailed.Issues.Length==1&&runFailed.Items.Length==1,"unavailable Run journal retains independent Startup folder backup");
        var orphanId=Guid.NewGuid().ToString("N");
        folderProviders=Empty();folderProviders.StartupFolder=token=>new StartupFolderSnapshot{IsAvailable=true,Entries=new[]{
            new StartupFolderEntry{BackupId=orphanId,BackupPath=ArchivePath+".held",State=StartupFolderState.Unavailable},
            new StartupFolderEntry{BackupId=orphanId,BackupPath=ArchivePath+".intent",State=StartupFolderState.Unavailable}}};
        var orphanFolder=Section(RecoveryOverview.Read(folderProviders,CancellationToken.None),RecoveryModule.Startup);
        Check(orphanFolder.Issues.Length==1&&orphanFolder.Items.Length==1&&!orphanFolder.Items[0].Recorded&&
            orphanFolder.Items[0].Status==RecoveryStatus.Unavailable&&orphanFolder.Items[0].LocalPaths.Length==0,
            "GUID-like orphan metadata grouped as one unverified observation, not a recorded transaction or export path");
        var services=Section(snapshot,RecoveryModule.Services);
        Check(services.Items.Length==7&&services.Items.Count(i=>i.Status==RecoveryStatus.RollbackReview)==2&&
            services.Items.Count(i=>i.Status==RecoveryStatus.FinalizeReview)==1&&services.Items.Count(i=>i.Status==RecoveryStatus.Conflict)==1&&
            services.Items.Count(i=>i.Status==RecoveryStatus.Unresolved)==2&&
            services.Items.Count(i=>i.Status==RecoveryStatus.Unavailable&&!i.Recorded)==1,
            "service startup/runtime backups, pending and unverified intent, and unknown journal presence");
        var legacyStartup=StartupService("MapsBroker","Unverified");
        var interruptedStartup=StartupService("Fax","Unverified");interruptedStartup.Backup.Version=2;
        var legacyOriginal=StartupService("RetailDemo","Original");legacyOriginal.Backup.Version=1;legacyOriginal.Backup.VerifiedTarget=false;
        var inverseStartup=StartupService("WMPNetworkSvc","Changed");inverseStartup.Backup.RestorePending=true;
        var inverseRuntime=RuntimeService("XblAuthManager","Changed");inverseRuntime.RuntimeBackup.Version=2;inverseRuntime.RuntimeBackup.RestorePending=true;
        var serviceRecords=Empty();serviceRecords.Services=token=>new[]{legacyStartup,interruptedStartup,legacyOriginal,inverseStartup,inverseRuntime};
        var startupRecovery=Section(RecoveryOverview.Read(serviceRecords,CancellationToken.None),RecoveryModule.Services);
        Check(startupRecovery.Items.Count(i=>i.Status==RecoveryStatus.Unresolved)==4&&
            startupRecovery.Items.Count(i=>i.Status==RecoveryStatus.FinalizeReview)==1,
            "legacy or interrupted service target and interrupted inverse requests require review while original state permits finalization");
        var datedStartup=StartupService("MapsBroker","Changed");
        var datedRuntime=RuntimeService("Fax","Changed");
        datedRuntime.RuntimeBackup.Version=2;
        var datedUtc=new DateTime(2026,1,2,3,4,5,DateTimeKind.Utc).AddTicks(1234);
        datedStartup.Backup.CreatedUtcTicks=datedUtc.Ticks;
        datedRuntime.RuntimeBackup.CreatedUtcTicks=datedUtc.AddSeconds(1).Ticks;
        var datedProviders=Empty();datedProviders.Services=token=>new[]{datedStartup,datedRuntime,legacyOriginal};
        var datedSection=Section(RecoveryOverview.Read(datedProviders,CancellationToken.None),RecoveryModule.Services);
        Check(datedSection.Items.Count(i=>i.RecordedUtc.HasValue)==2&&
            datedSection.Items.Any(i=>i.RecordedUtc==datedUtc)&&datedSection.Items.Any(i=>i.RecordedUtc==datedUtc.AddSeconds(1))&&
            datedSection.Items.All(i=>!i.RecordedUtc.HasValue||i.RecordedUtc.Value.Kind==DateTimeKind.Utc),
            "service backup timestamps retain exact numeric UTC evidence while legacy time remains unavailable");
        var storage=Section(snapshot,RecoveryModule.StorageCleanup);
        Check(storage.Items.Count(i=>i.Status==RecoveryStatus.RollbackReview)==2&&
            storage.Items.Count(i=>i.Status==RecoveryStatus.ArchiveReview)==2&&
            storage.Items.Count(i=>i.Status==RecoveryStatus.Conflict)==1&&
            storage.Items.Count(i=>i.Status==RecoveryStatus.Unavailable)==1&&
            storage.Items.Count(i=>i.Status==RecoveryStatus.Completed)==1&&
            storage.Items.Count(i=>i.Status==RecoveryStatus.Unresolved)==2,
            "storage restore review, archive review, conflict, unavailable, completed and unresolved");
        Check(storage.Items.Count(i=>!i.Recorded)==1,"archive without readable session is not counted as a recorded transaction");
        var pendingRestore=Empty();pendingRestore.Storage=()=>new[]{Storage("RestorePending",true,false,true),Storage("RestoredOriginalMissing",false,false,true)};
        var pendingStorage=Section(RecoveryOverview.Read(pendingRestore,CancellationToken.None),RecoveryModule.StorageCleanup);
        Check(pendingStorage.Items.Count(i=>i.Status==RecoveryStatus.FinalizeReview)==1&&pendingStorage.Items.Count(i=>i.Status==RecoveryStatus.Unresolved)==1,
            "cleanup interruption and finalized missing original have distinct recovery statuses");
        var detached=Storage("Removed",true,true,true);detached.ArchiveVolumeId=Guid.NewGuid();detached.ArchiveVolumeUnavailable=true;
        var detachedReleased=Storage("Released",false,false,false);detachedReleased.ArchiveVolumeUnavailable=true;
        var external=Empty();external.Storage=()=>new[]{detached,detachedReleased};
        var externalSection=Section(RecoveryOverview.Read(external,CancellationToken.None),RecoveryModule.StorageCleanup);
        Check(externalSection.Items.Count(i=>i.Status==RecoveryStatus.Unavailable)==1&&
            externalSection.Items.Count(i=>i.Status==RecoveryStatus.Completed)==1,
            "offline archive volume suppresses recovery actions while durable release remains completed");
        var sourceUnavailable=Empty();
        sourceUnavailable.Storage=()=>new[]{Storage("SourceVolumeUnavailable",false,false,true)};
        var sourceRow=Section(RecoveryOverview.Read(sourceUnavailable,CancellationToken.None),RecoveryModule.StorageCleanup).Items.Single();
        Check(sourceRow.Status==RecoveryStatus.Unavailable&&sourceRow.Observation.English=="Original volume unavailable"&&
            sourceRow.Detail.English.Contains("archive can still be verified"),
            "original volume unavailability is distinct from an unavailable backup in Recovery Center");

        string report=RecoveryOverview.Report(snapshot,true,false);
        string russian=RecoveryOverview.Report(snapshot,false,false);
        foreach(string value in new[]{Secret,StartupCommand,"--token",OriginalPath,ArchivePath,RemotePath,
            "PCI\\OWNER_INSTANCE",driver.Selection.Name,"FileToRestore.txt","archive.gz"}){
            Check(!report.Contains(value)&&!russian.Contains(value),"default reports exclude sensitive fixture data: "+value.Split('\\').Last().Split(' ').First().Replace(Secret,"[fixture]"));
        }
        Check(report.Contains(startup.BackupId.Value.ToString("D"))&&report.Contains(driver.Id.ToString("D"))&&
            report.Contains("Rollback candidate")&&report.Contains("Completed in journal")&&report.Contains("Archive review available"),
            "report includes safe record references and distinct candidate/history statuses");
        string withPaths=RecoveryOverview.Report(snapshot,true,true);
        Check(withPaths.Contains(OriginalPath)&&withPaths.Contains(ArchivePath)&&
            withPaths.Contains(System.IO.Path.Combine(DriverCenter.BackupRoot,driver.BackupId.Value.ToString("N"))),
            "explicit path inclusion includes recorded local file and backup paths");
        Check(!withPaths.Contains(RemotePath)&&!withPaths.Contains(":alternate")&&!withPaths.Contains(Secret)&&
            !withPaths.Contains("--token")&&!withPaths.Contains("PCI\\OWNER_INSTANCE"),
            "opt-in paths still exclude remote paths, streams, commands, device identities and raw errors");

        providers=Empty();
        var unavailable=RuntimeService("MapsBroker","Changed");unavailable.RuntimeObservation=null;
        var blocked=RuntimeService("Fax","Blocked");
        var recovered=RuntimeService("RetailDemo","Original");recovered.RuntimeUnavailable=Secret;
        var conflict=RuntimeService("WMPNetworkSvc","Conflict");
        var replaced=StartupService("XboxNetApiSvc","Changed");replaced.Configuration.ServiceType=1;replaced.Supported=false;
        var both=StartupService("XblAuthManager","Changed");
        both.RuntimeBackup=new ServiceRuntimeBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Configuration=both.Configuration,
            Original=new ServiceRuntimeObservation{State=ServiceRuntimeState.Stopped},Target=ServiceRuntimeState.Running,VerifiedTarget=Running()};
        both.RuntimeObservation=Running();
        providers.Services=token=>new[]{unavailable,blocked,recovered,conflict,both,replaced};
        var checks=Section(RecoveryOverview.Read(providers,CancellationToken.None),RecoveryModule.Services);
        Check(checks.Items.Count(i=>i.Status==RecoveryStatus.Unavailable)==1&&
            checks.Items.Count(i=>i.Status==RecoveryStatus.FinalizeReview)==1&&
            checks.Items.Count(i=>i.Status==RecoveryStatus.Conflict)==2&&
            checks.Items.Count(i=>i.Status==RecoveryStatus.Unresolved)==3,
            "service unavailable observations, blocked runtime rollback, natural finalization and interlocked journals");
        var shared=RuntimeService("Fax","Changed");shared.Configuration.ServiceType=0x20;shared.RuntimeBackup.Configuration.ServiceType=0x20;
        providers=Empty();providers.Services=token=>new[]{shared};
        Check(Section(RecoveryOverview.Read(providers,CancellationToken.None),RecoveryModule.Services).Items.Single().Status==RecoveryStatus.Unavailable,
            "legacy shared-host target remains manual recovery in overview");

        providers=Empty();
        providers.ProfileHistory=()=>{throw new IOException(OriginalPath+" "+Secret);};
        providers.ProfileKeys=()=>new[]{"extensions"};
        providers.Drivers=()=>{throw new UnauthorizedAccessException(OriginalPath+" "+Secret);};
        providers.Startup=()=>new[]{startup};
        providers.Storage=()=>new[]{removed};
        var partial=RecoveryOverview.Read(providers,CancellationToken.None);
        Check(Section(partial,RecoveryModule.Profiles).Issues.Length==1&&Section(partial,RecoveryModule.Profiles).Items.Length==1,
            "profile history failure leaves candidates available");
        Check(Section(partial,RecoveryModule.Drivers).Issues.Length==1&&
            Section(partial,RecoveryModule.Startup).Items.Length==1&&Section(partial,RecoveryModule.StorageCleanup).Items.Length==1,
            "provider failure does not suppress independent journals");
        Check(!RecoveryOverview.Report(partial,true,false).Contains(Secret)&&!RecoveryOverview.Report(partial,true,true).Contains("access denied "+OriginalPath),
            "provider exception details are excluded from reports");

        var empty=RecoveryOverview.Read(Empty(),CancellationToken.None);
        Check(empty.Sections.All(section=>section.Items.Length==0&&section.Issues.Length==0),
            "empty successful providers remain distinguishable from unavailable providers");

        int reads=0;
        providers=Empty();
        providers.ProfileHistory=()=>{reads++;return "No changes recorded.";};
        using(var cancellation=new CancellationTokenSource()){
            cancellation.Cancel();
            try{RecoveryOverview.Read(providers,cancellation.Token);throw new InvalidOperationException("Pre-canceled scan completed.");}
            catch(OperationCanceledException){Check(reads==0,"pre-cancellation prevents reads");}
        }
        using(var cancellation=new CancellationTokenSource()){
            providers.Startup=()=>{cancellation.Cancel();return new StartupEntry[0];};
            providers.Services=token=>{reads+=100;return new ServiceEntry[0];};
            try{RecoveryOverview.Read(providers,cancellation.Token);throw new InvalidOperationException("Canceled scan completed.");}
            catch(OperationCanceledException){Check(reads==1,"cancellation between providers stops later reads");}
        }
    }
}
