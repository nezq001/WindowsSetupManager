using System;
using System.Linq;
using Wsm;

internal static class UnifiedScanTests
{
    private static void Assert(bool value,string name){
        if(!value) throw new InvalidOperationException("Unified driver scan: "+name);
        Console.WriteLine("PASS unified driver scan: "+name);
    }
    internal static void Run(){
        var ok=new DriverInventory{Name="Working network",Instance="OK",Class="Net",Inf="oem2.inf",Provider="Intel",Version="1.0",HardwareIds=new[]{"PCI\\EXACT"},CompatibleIds=new[]{"PCI\\COMPAT"},Problem=0};
        var missing=new DriverInventory{Name="Unbound device",Instance="MISSING",Class="Net",HardwareIds=new[]{"PCI\\EXACT"},Problem=28};
        var issue=new DriverInventory{Name="Faulty device",Instance="ISSUE",Class="Net",Inf="oem8.inf",Version="1.0",Problem=10};
        var bridge=new DriverInventory{Name="Bridge",Instance=@"PCI\BRIDGE",Class="System",Inf="pci.inf",Version="1.0",
            HardwareIds=new[]{"PCI\\BRIDGE"},CompatibleIds=new[]{@"PCI\CC_060400"},Problem=0};
        var newer=new DriverCandidate{Name="Working network",Instance="OK",Provider="Intel",CurrentProvider="Intel",CurrentInf="oem2.inf",Inf="oem3.inf",Version="2.0",CurrentVersion="1.0"};
        var alternate=new DriverCandidate{Name="Working network",Instance="OK",Provider="Different",CurrentProvider="Intel",CurrentInf="oem2.inf",Inf="oem4.inf",Version="9.0",CurrentVersion="1.0"};
        var offers=new[]{
            new DriverUpdateOffer{Key="first",Title="WUA offer",Class="Net",HardwareId="PCI\\EXACT",StageAllowed=true},
            new DriverUpdateOffer{Key="compatible",Title="WUA compatible",Class="Net",HardwareId="PCI\\COMPAT",StageAllowed=true},
            new DriverUpdateOffer{Key="bridge",Title="Bridge",Class="System",HardwareId="PCI\\BRIDGE",StageAllowed=true},
            new DriverUpdateOffer{Key="unknown",Title="Other",Class="Net",HardwareId="PCI\\UNKNOWN",StageAllowed=true}
        };
        var vendor=new VendorDevice{Vendor="Intel",Name="Working network",Instance="OK",Download="https://downloadmirror.intel.com/file.zip"};
        var portal=new VendorDevice{Vendor="Realtek",Name="Realtek Ethernet",Instance=@"PCI\VEN_10EC&DEV_8125\TEST",Class="Net",
            HardwareIds=new[]{@"PCI\VEN_10EC&DEV_8125"},Portal="https://www.realtek.com/Download/ToDownload?downloadid=1",PackageVersion="11.034.50"};
        var result=UnifiedDriverScan.Compose(new[]{ok,missing,issue,bridge},new[]{newer,alternate},offers,new[]{vendor,portal},true);
        Assert(result.DeviceCount==4 && result.Local.Length==2,"preserves inventory and install candidates");
        Assert(result.Offers.Any(r=>r.Status=="missing" && r.Instance=="MISSING") && result.Offers.Any(r=>r.Status=="problem" && r.Instance=="ISSUE"),"separates missing and faulty devices");
        Assert(result.Offers.Any(r=>r.Status=="update" && r.Candidate==newer) && result.Offers.Any(r=>r.Status=="alternate" && r.Candidate==alternate),"version comparison respects provider");
        Assert(result.Offers.Any(r=>r.WuaKey=="first" && r.Instance=="OK") && result.Offers.Any(r=>r.WuaKey=="compatible" && r.Instance=="OK"),"exact and compatible hardware ID matching");
        Assert(result.Offers.Any(r=>r.BatchEligible&&r.WuaKey=="first"&&r.ClassGuid==DriverTicket.ClassId("Net")),"eligible WUA offer can enter mixed selection");
        Assert(!result.Offers.Any(r=>r.Instance=="MISSING" && r.WuaKey!=null) && !result.Offers.Any(r=>r.WuaKey=="bridge"),"no unsafe queue for missing driver or chipset bridge");
        Assert(result.Offers.Any(r=>r.Title=="Other" && r.Status=="unavailable") && result.Offers.Any(r=>r.Vendor==vendor && r.Status=="vendor"),"unmatched and provisional source distinction");
        Assert(result.Offers.Any(r=>r.Vendor==portal && r.Status=="portal" && r.WuaKey==null),"portal requiring verification remains distinct");
        Assert(!result.Offers.Any(r=>r.Status=="portal"&&r.BatchEligible),"portal cannot enter automatic queue");
        Assert(UnifiedDriverScan.Compose(new DriverInventory[0],new DriverCandidate[0],new DriverUpdateOffer[0],new VendorDevice[0],false).Offers.Length==0,"empty search is valid");
    }
}
