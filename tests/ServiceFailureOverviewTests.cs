using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Wsm;

internal static class ServiceFailureOverviewTests
{
    private static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidOperationException(name);
        Console.WriteLine("PASS service failure policy: "+name);
    }
    private static void Reject(Action work,string name)
    {
        try{work();}catch(InvalidDataException){Check(true,name);return;}
        throw new InvalidOperationException("Accepted: "+name);
    }
    internal static void Run()
    {
        var size=512;
        int headerSize=Marshal.SizeOf(typeof(ServiceFailureOverview.FailureActions)),
            actionSize=Marshal.SizeOf(typeof(ServiceFailureOverview.NativeAction));
        var buffer=Marshal.AllocHGlobal(size);
        try{
            Marshal.Copy(new byte[size],0,buffer,size);
            Check(IntPtr.Size!=8||(headerSize==40&&actionSize==8),"x64 native layout");
            var empty=ServiceFailureOverview.ParsePolicy(buffer,size,CancellationToken.None);
            Check(empty.Actions.Length==0&&!empty.CommandPresent&&!empty.RebootMessagePresent,"empty configured policy");
            Check(!ServiceFailureOverview.ParseFlag(buffer,4),"false non-crash flag");
            Marshal.WriteInt32(buffer,-1);
            Check(ServiceFailureOverview.ParseFlag(buffer,4),"nonzero Win32 BOOL true");
            var header=new ServiceFailureOverview.FailureActions{Count=4,ResetSeconds=UInt32.MaxValue,Actions=IntPtr.Add(buffer,headerSize)};
            header.Command=IntPtr.Add(header.Actions,4*actionSize);
            header.RebootMessage=IntPtr.Add(header.Command,32);
            Marshal.StructureToPtr(header,buffer,false);
            uint[] types={1,2,3,99};
            for(int i=0;i<types.Length;i++)Marshal.StructureToPtr(new ServiceFailureOverview.NativeAction{Type=types[i],Delay=(uint)(i*500)},
                IntPtr.Add(header.Actions,i*actionSize),false);
            Marshal.Copy(new char[]{'S','E','C','R','E','T','\0'},0,header.Command,7);
            var policy=ServiceFailureOverview.ParsePolicy(buffer,size,CancellationToken.None);
            Check(policy.ResetSeconds==UInt32.MaxValue&&policy.Actions.Length==4&&policy.Actions[0].Type==1&&
                policy.Actions[3].Type==99&&policy.Actions[3].DelayMilliseconds==1500&&policy.CommandPresent&&!policy.RebootMessagePresent,
                "ordered numeric actions, exact delays, infinite reset and presence");
            var result=ServiceFailureOverview.ReadCore("Fixture",token=>policy,token=>true,CancellationToken.None);
            var report=ServiceFailureOverview.Report(result,true);
            Check(result.Status==ServiceFailureReadStatus.Available&&report.Contains("Never [4294967295]")&&
                report.Contains("Unknown action [99]")&&report.Contains("1500")&&report.Contains("Command present: Yes")&&
                !report.Contains("SECRET"),"report preserves numbers and omits contents");
            Check(ServiceFailureOverview.Report(result,false).Contains("Неизвестное действие"),"Russian report");
            result=ServiceFailureOverview.ReadCore("Fixture",token=>{throw new IOException("policy error");},token=>false,CancellationToken.None);
            Check(result.Status==ServiceFailureReadStatus.Partial&&result.Policy==null&&result.NonCrashFailures==false&&result.PolicyError!=null,
                "independent flag remains available when policy read fails");
            result=ServiceFailureOverview.ReadCore("Fixture",token=>policy,token=>{throw new IOException("flag error");},CancellationToken.None);
            Check(result.Status==ServiceFailureReadStatus.Partial&&result.Policy!=null&&!result.NonCrashFailures.HasValue&&result.FlagError!=null,
                "independent policy remains available when flag read fails");
            result=ServiceFailureOverview.ReadCore("Fixture",token=>{throw new IOException("policy error");},token=>{throw new IOException("flag error");},CancellationToken.None);
            Check(result.Status==ServiceFailureReadStatus.Unavailable&&result.Policy==null&&!result.NonCrashFailures.HasValue,"unavailable distinct from empty");
            var original=header;
            header.Count=UInt32.MaxValue;Marshal.StructureToPtr(header,buffer,false);
            Reject(()=>ServiceFailureOverview.ParsePolicy(buffer,size,CancellationToken.None),"huge action count rejected");
            header=original;header.Actions=IntPtr.Add(buffer,size-1);Marshal.StructureToPtr(header,buffer,false);
            Reject(()=>ServiceFailureOverview.ParsePolicy(buffer,size,CancellationToken.None),"action array exceeds buffer");
            header=original;header.Command=IntPtr.Add(buffer,-1);Marshal.StructureToPtr(header,buffer,false);
            Reject(()=>ServiceFailureOverview.ParsePolicy(buffer,size,CancellationToken.None),"command pointer before buffer");
            header=original;header.Command=IntPtr.Add(buffer,size-2);Marshal.WriteInt16(header.Command,1);Marshal.StructureToPtr(header,buffer,false);
            Reject(()=>ServiceFailureOverview.ParsePolicy(buffer,size,CancellationToken.None),"unterminated command rejected");
            Reject(()=>ServiceFailureOverview.ParseFlag(buffer,3),"short BOOL rejected");
            Reject(()=>ServiceFailureOverview.ParsePolicy(buffer,headerSize-1,CancellationToken.None),"short header rejected");
            using(var cancellation=new CancellationTokenSource()){
                cancellation.Cancel();
                int calls=0;
                result=ServiceFailureOverview.ReadCore("Fixture",token=>{calls++;return policy;},token=>{calls++;return true;},cancellation.Token);
                Check(result.Status==ServiceFailureReadStatus.Cancelled&&calls==0,"pre-cancelled read avoids provider");
                Check(ServiceFailureOverview.Read("EventLog",cancellation.Token).Status==ServiceFailureReadStatus.Cancelled,"pre-cancelled native entry avoids SCM");
            }
            using(var cancellation=new CancellationTokenSource()){
                int flagReads=0;
                result=ServiceFailureOverview.ReadCore("Fixture",token=>{cancellation.Cancel();return policy;},
                    token=>{flagReads++;return true;},cancellation.Token);
                Check(result.Status==ServiceFailureReadStatus.Cancelled&&result.Policy!=null&&flagReads==0,"cancel after first observation retains partial policy");
            }
        }finally{Marshal.FreeHGlobal(buffer);}
    }
}
