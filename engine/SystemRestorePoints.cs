using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.Threading;

namespace Wsm
{
    public enum RestorePointInventoryStatus { Complete, Partial, Unavailable, Cancelled }
    public enum RestorePointCreationStatus { Confirmed, Unconfirmed, ProviderFailed, Rejected, Cancelled }
    public sealed class RestorePointInfo
    {
        public uint Sequence {get;internal set;}
        public string Description {get;internal set;}
        public string RawCreationTime {get;internal set;}
        public DateTime? CreatedUtc {get;internal set;}
        public uint? PointType {get;internal set;}
        public uint? EventType {get;internal set;}
    }
    public sealed class RestorePointInventory
    {
        public RestorePointInventoryStatus Status {get;internal set;}
        public bool ClientWindows {get;internal set;}
        public bool Administrator {get;internal set;}
        public DateTime ObservedUtc {get;internal set;}
        public RestorePointInfo[] Points {get;internal set;}
        public string Detail {get;internal set;}
        public bool CanPrepare{get{return Status==RestorePointInventoryStatus.Complete&&ClientWindows&&Administrator;}}
    }
    public sealed class RestorePointPlan
    {
        public string Description {get;private set;}
        public DateTime PreparedUtc {get;private set;}
        private readonly RestorePointInfo[] baseline;
        private int used;
        internal RestorePointPlan(RestorePointInfo[] points)
        {
            Description=SystemRestorePoints.DescriptionPrefix+Guid.NewGuid().ToString("N");baseline=points.OrderBy(p=>p.Sequence).Select(Copy).ToArray();PreparedUtc=DateTime.UtcNow;
        }
        internal bool Consume(){return Interlocked.Exchange(ref used,1)==0;}
        internal bool SameBaseline(RestorePointInventory inventory)
        {
            var current=inventory.Points.OrderBy(p=>p.Sequence).ToArray();
            return baseline.Length==current.Length&&baseline.Zip(current,SamePoint).All(match=>match);
        }
        internal bool IsNew(uint id){return !baseline.Any(point=>point.Sequence==id);}
        private static RestorePointInfo Copy(RestorePointInfo point)
        {
            return new RestorePointInfo{Sequence=point.Sequence,Description=point.Description,RawCreationTime=point.RawCreationTime,
                CreatedUtc=point.CreatedUtc,PointType=point.PointType,EventType=point.EventType};
        }
        private static bool SamePoint(RestorePointInfo left,RestorePointInfo right)
        {
            return left.Sequence==right.Sequence&&String.Equals(left.Description,right.Description,StringComparison.Ordinal)&&
                String.Equals(left.RawCreationTime,right.RawCreationTime,StringComparison.Ordinal)&&left.CreatedUtc==right.CreatedUtc&&
                left.PointType==right.PointType&&left.EventType==right.EventType;
        }
    }
    public sealed class RestorePointCreationResult
    {
        public RestorePointCreationStatus Status {get;internal set;}
        public string Description {get;internal set;}
        public bool RequestStarted {get;internal set;}
        public uint? ProviderCode {get;internal set;}
        public RestorePointInfo Point {get;internal set;}
        public RestorePointInventory Readback {get;internal set;}
        public string Detail {get;internal set;}
    }
    internal interface IRestorePointBackend
    {
        RestorePointInventory Read(CancellationToken cancellation);
        uint Create(string description,CancellationToken cancellation,Action submitting);
    }
    public static class SystemRestorePoints
    {
        internal const int MaxPoints=1024;
        internal const string DescriptionPrefix="Winquora restore point ";
        private static int creationActive;

        internal static bool ValidDescription(string description)
        {
            Guid id;
            return description!=null&&description.StartsWith(DescriptionPrefix,StringComparison.Ordinal)&&
                Guid.TryParseExact(description.Substring(DescriptionPrefix.Length),"N",out id)&&id!=Guid.Empty&&
                String.Equals(description,DescriptionPrefix+id.ToString("N"),StringComparison.Ordinal);
        }
        public static RestorePointInventory Read(CancellationToken cancellation)
        {
            return new WmiRestorePointBackend().Read(cancellation);
        }
        public static RestorePointPlan Prepare(RestorePointInventory inventory)
        {
            if(!ValidComplete(inventory))throw new InvalidOperationException("A complete elevated client inventory is required.");
            return new RestorePointPlan(inventory.Points);
        }
        private static bool ValidComplete(RestorePointInventory inventory)
        {
            return inventory!=null&&inventory.CanPrepare&&inventory.Points!=null&&inventory.Points.Length<=MaxPoints&&
                inventory.Points.All(ValidPoint)&&
                inventory.Points.Select(p=>p.Sequence).Distinct().Count()==inventory.Points.Length;
        }
        private static bool ValidPoint(RestorePointInfo point)
        {
            return point!=null&&point.Description!=null&&point.Description.Length<=1024&&point.CreatedUtc.HasValue&&
                point.CreatedUtc.Value.Kind==DateTimeKind.Utc&&ParseCreationTime(point.RawCreationTime)==point.CreatedUtc&&
                point.PointType.HasValue&&point.EventType.HasValue;
        }
        public static RestorePointCreationResult CreateApproved(RestorePointPlan approved,CancellationToken cancellation)
        {
            return CreateCore(new WmiRestorePointBackend(),approved,cancellation,7);
        }
        internal static RestorePointCreationResult CreateCore(IRestorePointBackend backend,RestorePointPlan approved,CancellationToken cancellation,
            int observations=1,Func<TimeSpan> elapsed=null,Action<TimeSpan,CancellationToken> wait=null)
        {
            if(approved==null)throw new ArgumentNullException("approved");
            var result=new RestorePointCreationResult{Description=approved.Description,Status=RestorePointCreationStatus.Rejected};
            if(!approved.Consume()){result.Detail="This approved request has already been used.";return result;}
            if(cancellation.IsCancellationRequested){result.Status=RestorePointCreationStatus.Cancelled;return result;}
            if(!ValidDescription(approved.Description)){result.Detail="Invalid approved restore point description.";return result;}
            if(Interlocked.CompareExchange(ref creationActive,1,0)!=0){
                result.Detail="A restore point request is already active in this process.";return result;
            }
            DateTime submittedUtc=DateTime.MinValue;
            try{
                var before=backend.Read(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if(!ValidComplete(before)||!approved.SameBaseline(before)||
                    before.Points.Any(p=>String.Equals(p.Description,approved.Description,StringComparison.Ordinal))){
                    result.Detail="Restore point inventory or permissions changed. Refresh and review a new request.";
                    return result;
                }
                cancellation.ThrowIfCancellationRequested();
                result.ProviderCode=backend.Create(approved.Description,cancellation,()=>{submittedUtc=DateTime.UtcNow;result.RequestStarted=true;});
                // A request already submitted cannot be recalled. Cancellation
                // stops verification; providers may still complete the operation.
                if(result.ProviderCode!=0){
                    result.Status=RestorePointCreationStatus.ProviderFailed;
                    return result;
                }
                cancellation.ThrowIfCancellationRequested();
                Verify(backend,approved,result,submittedUtc,cancellation,observations,elapsed,wait);
                return result;
            }catch(OperationCanceledException){
                result.Status=result.RequestStarted?RestorePointCreationStatus.Unconfirmed:RestorePointCreationStatus.Cancelled;
                if(result.RequestStarted)result.Detail="Verification cancelled after submission; Windows may still finish this request.";
            }catch(Exception error){
                result.Status=result.RequestStarted?RestorePointCreationStatus.Unconfirmed:RestorePointCreationStatus.Rejected;
                result.Detail=Bound(error);
            }finally{Interlocked.Exchange(ref creationActive,0);}
            return result;
        }
        private static void Verify(IRestorePointBackend backend,RestorePointPlan approved,RestorePointCreationResult result,
            DateTime submittedUtc,CancellationToken cancellation,int observations,Func<TimeSpan> elapsed,Action<TimeSpan,CancellationToken> wait)
        {
            var watch=Stopwatch.StartNew();
            var budget=TimeSpan.FromSeconds(12);
            if(elapsed==null)elapsed=()=>watch.Elapsed;
            if(wait==null)wait=(duration,token)=>{token.WaitHandle.WaitOne(duration);token.ThrowIfCancellationRequested();};
            result.Status=RestorePointCreationStatus.Unconfirmed;
            for(int attempt=0;attempt<observations;attempt++){
                cancellation.ThrowIfCancellationRequested();
                if(attempt!=0&&elapsed()>=budget)break;
                try{
                    result.Readback=backend.Read(cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    if(InspectReadback(approved,result,submittedUtc))return;
                }catch(OperationCanceledException){throw;}
                catch(Exception error){
                    result.Detail="Restore point readback failed: "+Bound(error);
                }
                TimeSpan remaining=budget-elapsed();
                if(attempt+1>=observations||remaining<=TimeSpan.Zero)break;
                wait(remaining<TimeSpan.FromSeconds(2)?remaining:TimeSpan.FromSeconds(2),cancellation);
            }
        }
        // Return true for a terminal observation. A missing/partial read may
        // become available; contradictory complete exact identity must remain unconfirmed.
        private static bool InspectReadback(RestorePointPlan approved,RestorePointCreationResult result,DateTime submittedUtc)
        {
            var inventory=result.Readback;
            if(!ValidComplete(inventory)){
                result.Detail="Windows returned success, but restore point readback was incomplete or unavailable"+
                    (inventory==null?".":": "+inventory.Status+". "+(inventory.Detail??""));
                return false;
            }
            var exact=inventory.Points.Where(p=>String.Equals(p.Description,approved.Description,StringComparison.Ordinal)).ToArray();
            if(exact.Length==0){
                result.Detail="Windows returned success, but the requested description was absent from the observed restore points. Windows may skip creation due to its frequency policy.";
                return false;
            }
            if(exact.Length!=1){
                result.Detail="Windows returned success, but more than one restore point had the requested description.";
                return true;
            }
            var point=exact[0];
            if(!approved.IsNew(point.Sequence)||point.PointType!=12||(point.EventType!=100&&point.EventType!=101)||
                !PlausibleCreation(point.CreatedUtc.Value,submittedUtc,DateTime.UtcNow)){
                result.Detail=String.Format(CultureInfo.InvariantCulture,
                    "Windows returned success, but exact-name point sequence {0}, type {1}, event {2}, UTC {3:o} did not meet verification requirements (new sequence, type 12, event 100/101, current request timestamp).",
                    point.Sequence,point.PointType,point.EventType,point.CreatedUtc.Value);
                return true;
            }
            result.Point=point;result.Status=RestorePointCreationStatus.Confirmed;return true;
        }
        // WMI creation time must be close to the observed request window.
        // Two minutes tolerate timestamp precision and modest wall-clock adjustment.
        internal static bool PlausibleCreation(DateTime created,DateTime submitted,DateTime verified)
        {
            if(submitted==DateTime.MinValue||verified<submitted-TimeSpan.FromMinutes(2))return false;
            return created>=submitted-TimeSpan.FromMinutes(2)&&created<=verified+TimeSpan.FromMinutes(2);
        }
        internal static string Bound(Exception error)
        {
            string message=error.GetBaseException().Message??"Unknown error";
            return message.Length>1024?message.Substring(0,1024):message;
        }
        internal static DateTime? ParseCreationTime(string value)
        {
            // WMI DMTF timestamps encode the offset in minutes. Preserve exact
            // UTC microseconds and decline wildcard/unknown components.
            if(String.IsNullOrEmpty(value)||value.Length!=25||value[14]!='.'||
                (value[21]!='+'&&value[21]!='-')||value.Where((ch,i)=>i!=14&&i!=21).Any(ch=>ch<'0'||ch>'9'))return null;
            DateTime local;
            int offset;
            if(!DateTime.TryParseExact(value.Substring(0,21),"yyyyMMddHHmmss.ffffff",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out local)||!Int32.TryParse(value.Substring(22),NumberStyles.None,CultureInfo.InvariantCulture,out offset))return null;
            try{return DateTime.SpecifyKind(local.AddMinutes(value[21]=='+'?-offset:offset),DateTimeKind.Utc);}
            catch(ArgumentOutOfRangeException){return null;}
        }
    }
    internal sealed class WmiRestorePointBackend : IRestorePointBackend
    {
        private static bool Administrator()
        {
            using(var identity=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        private static ManagementObjectSearcher Search(string ns,string query)
        {
            return new ManagementObjectSearcher(new ManagementScope(ns),new ObjectQuery(query),
                new EnumerationOptions{ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromSeconds(5)});
        }
        private static bool Client(CancellationToken cancellation)
        {
            using(var searcher=Search(@"root\cimv2","SELECT ProductType FROM Win32_OperatingSystem"))
            using(var rows=searcher.Get()){
                foreach(ManagementObject row in rows)using(row){
                    cancellation.ThrowIfCancellationRequested();
                    return row["ProductType"]!=null&&Convert.ToUInt32(row["ProductType"],CultureInfo.InvariantCulture)==1;
                }
            }
            return false;
        }
        public RestorePointInventory Read(CancellationToken cancellation)
        {
            var points=new List<RestorePointInfo>();
            var result=new RestorePointInventory{Status=RestorePointInventoryStatus.Unavailable};
            var clock=Stopwatch.StartNew();
            try{
                cancellation.ThrowIfCancellationRequested();
                result.Administrator=Administrator();
                result.ClientWindows=Client(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if(!result.ClientWindows){result.Detail="Windows client installation was not confirmed.";return result;}
                bool malformed=false;int reviewed=0;
                using(var searcher=Search(@"root\default","SELECT SequenceNumber, Description, CreationTime, RestorePointType, EventType FROM SystemRestore"))
                using(var rows=searcher.Get()){
                    foreach(ManagementObject row in rows)using(row){
                        cancellation.ThrowIfCancellationRequested();
                        if(reviewed++>=SystemRestorePoints.MaxPoints||clock.Elapsed>=TimeSpan.FromSeconds(15)){
                            malformed=true;break;
                        }
                        if(row["SequenceNumber"]==null){malformed=true;continue;}
                        var point=new RestorePointInfo{
                            Sequence=Convert.ToUInt32(row["SequenceNumber"],CultureInfo.InvariantCulture),
                            Description=row["Description"] as string,RawCreationTime=row["CreationTime"] as string,
                            PointType=row["RestorePointType"] as uint?,EventType=row["EventType"] as uint?};
                        point.CreatedUtc=SystemRestorePoints.ParseCreationTime(point.RawCreationTime);
                        if(point.Description==null||point.Description.Length>1024||!point.CreatedUtc.HasValue||!point.PointType.HasValue||!point.EventType.HasValue){
                            malformed=true;
                            if(point.Description!=null&&point.Description.Length>1024)point.Description=point.Description.Substring(0,1024);
                        }
                        points.Add(point);
                    }
                }
                cancellation.ThrowIfCancellationRequested();
                if(clock.Elapsed>=TimeSpan.FromSeconds(15)||points.Select(p=>p.Sequence).Distinct().Count()!=points.Count)malformed=true;
                result.Status=malformed?RestorePointInventoryStatus.Partial:RestorePointInventoryStatus.Complete;
                if(malformed)result.Detail="Some restore point records were incomplete or the read limit was reached.";
            }catch(OperationCanceledException){result.Status=RestorePointInventoryStatus.Cancelled;}
            catch(Exception error){
                result.Status=cancellation.IsCancellationRequested?RestorePointInventoryStatus.Cancelled:
                    points.Count==0?RestorePointInventoryStatus.Unavailable:RestorePointInventoryStatus.Partial;
                result.Detail=SystemRestorePoints.Bound(error);
            }finally{
                result.ObservedUtc=DateTime.UtcNow;
                result.Points=points.OrderByDescending(p=>p.CreatedUtc).ThenByDescending(p=>p.Sequence).ToArray();
            }
            return result;
        }
        public uint Create(string description,CancellationToken cancellation,Action submitting)
        {
            // The only mutation here is the fixed, explicitly approved creation.
            // Checkpoint-Computer uses BEGIN_SYSTEM_CHANGE in the same WMI method.
            cancellation.ThrowIfCancellationRequested();
            if(!SystemRestorePoints.ValidDescription(description))throw new InvalidOperationException("Invalid restore point description.");
            if(!Administrator()||!Client(cancellation))throw new InvalidOperationException("Elevated Windows client session required.");
            cancellation.ThrowIfCancellationRequested();
            var scope=new ManagementScope(@"root\default",new ConnectionOptions{
                Impersonation=ImpersonationLevel.Impersonate,EnablePrivileges=true});
            using(var provider=new ManagementClass(scope,new ManagementPath("SystemRestore"),null))
            using(var input=provider.GetMethodParameters("CreateRestorePoint")){
                input["Description"]=description;
                input["RestorePointType"]=12u;
                input["EventType"]=100u;
                cancellation.ThrowIfCancellationRequested();
                if(!Administrator())throw new InvalidOperationException("Administrator session required.");
                var options=new InvokeMethodOptions{Timeout=TimeSpan.FromMinutes(5)};
                submitting();
                using(var output=provider.InvokeMethod("CreateRestorePoint",input,options)){
                    if(output==null||output["ReturnValue"]==null)throw new IOException("System Restore returned no result code.");
                    return Convert.ToUInt32(output["ReturnValue"],CultureInfo.InvariantCulture);
                }
            }
        }
    }
}
