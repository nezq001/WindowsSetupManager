using System;
using System.IO;
using Wsm;

internal static class VendorSourcesTests
{
    private static void Check(bool condition,string message)
    {
        if(!condition)throw new InvalidDataException(message);
    }

    private static void RejectUpdate(Action action,string description)
    {
        try{action();}catch(InvalidOperationException){return;}
        throw new InvalidDataException("Accepted "+description+".");
    }

    private static void TestUpdateSelection()
    {
        string generic=@"PCI\VEN_8086&DEV_15B7",specific=generic+"&SUBSYS_00018086";
        string[] ids={specific,generic};
        var device=VendorDrivers.Match("Intel Ethernet",specific+@"\FIXTURE","Net",ids);
        var original=new DriverCandidate{Instance=device.Instance,ClassGuid=DriverTicket.ClassId(device.Class),
            CurrentInf="oem12.inf",CurrentProvider="Intel Corporation",CurrentVersion="1.0.0.0"};
        string root=Path.Combine(Path.GetTempPath(),"WSM-selection-fixture");
        Func<string,string,string,string,VendorInfCandidate> candidate=(file,provider,version,hardware)=>
            new VendorInfCandidate(root,Path.Combine(root,file),provider,version,hardware,new string('a',64));
        var genericNewer=candidate("generic.inf","Intel","50.0.0.0",generic);
        var specificOlder=candidate("specific-older.inf","Intel","2.0.0.0",specific);
        var specificNewer=candidate("specific-newer.inf","Intel Corporation","3.0.0.0",specific);
        var wrongId=candidate("wrong.inf","Intel","100.0.0.0",@"PCI\VEN_8086&DEV_FFFF");
        var wrongProvider=candidate("impostor.inf","Other company","100.0.0.0",specific);
        var current=candidate("current.inf","Intel","1.0.0.0",specific);
        using(var inspection=new VendorInspection("fixture") {Device=device,
            Candidates=new[]{genericNewer,specificOlder,specificNewer,wrongId,wrongProvider,current}}){
            Check(VendorPackage.SelectUpdate(inspection,original)==specificNewer,"Specific hardware ID and highest comparable version not selected.");
            var tie=candidate("tie.inf","Intel","3.0.0.0",specific);
            inspection.Candidates=new[]{specificNewer,tie};
            RejectUpdate(()=>VendorPackage.SelectUpdate(inspection,original),"ambiguous equal-rank vendor package");
            inspection.Candidates=new[]{wrongId,wrongProvider,current};
            RejectUpdate(()=>VendorPackage.SelectUpdate(inspection,original),"unrelated or current vendor package");
            inspection.Candidates=new[]{specificNewer};
            original.Instance+=@"\OTHER";
            RejectUpdate(()=>VendorPackage.SelectUpdate(inspection,original),"vendor package for another device");
        }
        string inf=Path.Combine(Path.GetTempPath(),"WSM-ID-fixture-"+Guid.NewGuid().ToString("N")+".inf");
        try{
            File.WriteAllText(inf,"[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Net\r\nClassGuid={4d36e972-e325-11ce-bfc1-08002be10318}\r\n"+
                "[Manufacturer]\r\nIntel=Models,NTamd64\r\n[Models.NTamd64]\r\nGeneric=Install,"+generic+"\r\nSpecific=Install,"+specific+"\r\n");
            Check(InfModels.MatchingId(inf,ids)==specific,"Earlier generic model masked exact subsystem ID.");
            Check(InfModels.Supports(inf,generic),"Single hardware-ID matching regressed.");
            Check(!InfModels.Supports(inf,@"PCI\VEN_8086&DEV_FFFF"),"Unrelated hardware matched INF.");
        }finally{File.Delete(inf);}
        Console.WriteLine("PASS vendor automatic INF choice: hardware specificity, comparable version, provider, tie rejection and exact device identity.");
    }

    private static VendorDevice Device(string name,string cls,string hardware)
    {
        return VendorDrivers.Match(name,hardware+@"\FIXTURE",cls,new[]{hardware});
    }

    internal static void Run()
    {
        var wifi=Device("Intel(R) Wi-Fi 6E AX211 160MHz","Net",@"PCI\VEN_8086&DEV_51F0");
        Check(wifi!=null&&wifi.Download.EndsWith(".zip")&&wifi.Sha512.Length==128&&wifi.PackageVersion=="24.90.0","Missing official Wi-Fi package.");
        Check(Device("Intel(R) Wi-Fi 6 AX200","Net",@"PCI\VEN_8086&DEV_2723").Download==null,"Retired Wi-Fi chipset advertised as supported.");
        var wired=Device("Intel(R) Ethernet Connection I219-LM","Net",@"PCI\VEN_8086&DEV_15B7");
        Check(wired.Download.EndsWith(".zip")&&wired.Sha512.Length==128,"Missing official wired package.");
        var arc=Device("Intel(R) Arc(TM) A380 Graphics","Display",@"PCI\VEN_8086&DEV_56A5");
        Check(arc.Download.EndsWith(".exe")&&arc.Sha512.Length==128,"Missing official graphics package.");
        Check(VendorDrivers.SearchAll(new[]{wifi,wired,arc}).Length==3,"Pinned sources did not resolve offline.");
        const string netKvm=@"PCI\VEN_1AF4&DEV_1041&SUBSYS_11001AF4&REV_01";
        var virtio=Device("Ethernet","Net",netKvm);
        Check(virtio!=null&&virtio.Vendor=="VirtIO"&&virtio.Download==null&&VendorPackage.SupportsExtraction(virtio),"Missing local NetKVM import.");
        Check(Device("NetKVM","Display",netKvm)==null&&Device("NetKVM","Net",netKvm.Replace("REV_01","REV_02"))==null&&
            Device("NetKVM","Net",netKvm.Replace("11001AF4","11001AFF"))==null&&
            !VendorSignature.ProviderAllowed("VirtIO","Red Hat, Inc. other"),"Unapproved NetKVM device or provider.");
        var usb=Device("Realtek USB GbE Family Controller","Net",@"USB\VID_0BDA&PID_8153");
        Check(usb!=null&&usb.Page.Contains("cate_id=585"),"Missing USB network portal.");
        Check(Device("Realtek USB camera","Camera",@"USB\VID_0BDA&PID_8153")==null,"Camera incorrectly recognized as a networking device.");
        foreach(string bus in new[]{"HDAUDIO","INTELAUDIO"}){
            var audio=Device("Realtek Audio","Media",bus+@"\FUNC_01&VEN_10EC&DEV_0897");
            Check(audio!=null&&audio.Page.Contains("cate_id=593")&&audio.Download==null,"Missing Realtek audio portal.");
        }
        var realtek=Device("Realtek Gaming 2.5GbE Family Controller","Net",@"PCI\VEN_10EC&DEV_8125&SUBSYS_0A6E1028&REV_05");
        Check(realtek.Page.Contains("cate_id=584"),"Missing PCIe network portal.");
        Check(Device("Unrelated subsystem","Net",@"PCI\VEN_1234&DEV_8125&SUBSYS_000010EC")==null,"PCI subsystem mistaken for device vendor.");
        string portal=@"<table><tr><td><a href=""/Download/ToDownload?type=direct&amp;mode=first&amp;downloadid=4103"">download</a></td><td>Win11 Auto Installation Program (NetAdapterCx)</td><td>11.034.50</td><td></td><td></td></tr></table>";
        Check(VendorDrivers.ReadRealtekOffer(realtek,portal)&&realtek.Portal.Contains("downloadid=4103")&&realtek.Download==null,"Portal incorrectly parsed as a payload.");
        Check(!VendorDrivers.ReadRealtekOffer(realtek,portal.Replace("(NetAdapterCx)","(NetAdapterCx) (Power Saving)")),"Alternate power package incorrectly accepted.");
        Check(!VendorDrivers.ReadRealtekOffer(realtek,portal.Replace("/Download/ToDownload","https://not.vendor.example/Download/ToDownload")),"External portal incorrectly accepted.");

        // Structure corresponds to the public Microsoft Catalog detail page for DD312322-A58A-4484-8F73-9C880B395B1B.
        string details=@"<div><span id=""ScopedViewHandler_labelArchitecture_Separator"">Architecture:</span> AMD64 </div>
<div id=""productsDiv""><span>Supported products:</span> Windows 11 Client, version 24H2 and later, Servicing Drivers</div>
<span id=""ScopedViewHandler_driverProvider"">Realtek</span><span id=""ScopedViewHandler_driverClass"">Networking</span>
<span id=""ScopedViewHandler_version"">1125.30.508.2026</span>
<div id=""driverhwIDs""><div>pci\ven_10ec&amp;dev_8125&amp;subsys_0a6e1028&amp;rev_05</div><div>pci\ven_10ec&amp;dev_8125&amp;subsys_0a6f1028&amp;rev_05</div></div>";
        Check(VendorDrivers.CatalogVersion(realtek,details,26100)=="1125.30.508.2026","Exact official Catalog offer not recognized.");
        Check(VendorDrivers.CatalogVersion(realtek,details.Replace("rev_05","rev_04"),26100)==null,"Wrong hardware revision accepted.");
        Check(VendorDrivers.CatalogVersion(realtek,details.Replace("AMD64","ARM64"),26100)==null,"Wrong architecture accepted.");
        Check(VendorDrivers.CatalogVersion(realtek,details,22631)==null,"Newer OS-only driver accepted on an older build.");
        Check(VendorDrivers.CatalogVersion(realtek,details.Replace(">Realtek<",">Other provider<"),26100)==null,"Wrong provider accepted.");
        string url="https://catalog.s.download.windowsupdate.com/d/msdownload/update/driver/drvs/2026/10/d1dd068b-b5b6-4caf-82d5-41e0956bc4f6_941cc22ac8d37ef751bffcc022f50f37858b6a5d.cab";
        string payload="downloadInformation[0].files[0].url = '"+url+"';\n"+
            "downloadInformation[0].files[0].sha256 = 'oiLxrXyef5fnaCSZZ8N4eBuTuWjoQNS5rkJiRP7CzFI=';";
        string candidate,hash;
        Check(VendorDrivers.CatalogPayload(payload,out candidate,out hash)&&candidate==url&&hash=="A222F1AD7C9E7F97E768249967C378781B93B968E840D4B9AE426244FEC2CC52","Official CAB metadata not recognized.");
        Check(!VendorDrivers.CatalogPayload(payload.Replace("catalog.s.download.windowsupdate.com","untrusted.example"),out candidate,out hash),"Untrusted CAB download accepted.");
        Check(!VendorDrivers.CatalogPayload(payload.Replace(".cab",".exe"),out candidate,out hash),"Non-CAB package accepted.");
        Check(!VendorDrivers.CatalogPayload(payload.Split('\n')[0],out candidate,out hash),"Missing hash accepted.");
        Check(!VendorDrivers.Official(new Uri(url),"Realtek"),"Catalog CDN enabled outside a verified Catalog offer.");
        Console.WriteLine("PASS Intel pinned sources, Realtek portal, exact Catalog identity, platform, hash and source checks.");
        TestUpdateSelection();
    }
}
