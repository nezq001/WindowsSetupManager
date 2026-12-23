using System;
using System.Runtime.InteropServices;
using System.Threading;
using Wsm;

internal static class GamingDiagnosticsTests
{
    internal static void Run()
    {
        // Validate the ABI before interpreting native display configuration data.
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.ModeInfo))==64,"DISPLAYCONFIG_MODE_INFO layout");
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.VideoSignal))==48,"DISPLAYCONFIG_VIDEO_SIGNAL_INFO layout");
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.PathSource))==20,"DISPLAYCONFIG_PATH_SOURCE_INFO layout");
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.PathTarget))==48,"DISPLAYCONFIG_PATH_TARGET_INFO layout");
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.DisplayPath))==72,"DISPLAYCONFIG_PATH_INFO layout");
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.AdvancedColorInfo))==32,"DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO layout");
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.AdvancedColorInfo2))==36,"DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 layout");
        Require(Marshal.SizeOf(typeof(GamingDiagnostics.PowerStatus))==12,"SYSTEM_POWER_STATUS layout");
        var fractional=new GamingDiagnostics.Rational{Numerator=60000,Denominator=1001};
        Require(Math.Abs(fractional.Hertz.Value-59.94005994)<0.000001,"fractional refresh rate");
        Require(!new GamingDiagnostics.Rational{Numerator=60,Denominator=0}.Hertz.HasValue,"unknown denominator");
        Require(!new GamingDiagnostics.Rational{Numerator=0,Denominator=1}.Hertz.HasValue,"unknown rate");
        Require(GamingDiagnostics.ModeIndex(0x00020001,8,true)==2,"virtual mode uses upper half");
        Require(GamingDiagnostics.ModeIndex(0x00020001,8,false)==0x00020001,"legacy mode uses full index");
        var adapter=new GamingDiagnostics.Luid{LowPart=7,HighPart=8};
        var modes=new[]{new GamingDiagnostics.ModeInfo{InfoType=1,Id=3,Adapter=adapter}};
        Require(GamingDiagnostics.FindMode(modes,0,1,3,adapter).HasValue,"mode identity accepted");
        Require(!GamingDiagnostics.FindMode(modes,0,2,3,adapter).HasValue,"wrong mode type rejected");
        Require(!GamingDiagnostics.FindMode(modes,0,1,4,adapter).HasValue,"wrong monitor identity rejected");
        Require(!GamingDiagnostics.FindMode(modes,0,1,3,new GamingDiagnostics.Luid{LowPart=9,HighPart=8}).HasValue,"wrong adapter rejected");
        Require(!GamingDiagnostics.FindMode(modes,uint.MaxValue,1,3,adapter).HasValue,"invalid mode index rejected");
        var wcg=GamingDiagnostics.FormatAdvancedColor(new GamingDiagnostics.AdvancedColorInfo2{Flags=3|64|128,ActiveColorMode=1,BitsPerChannel=10},true);
        Require(wcg.Contains("HDR support: No")&&wcg.Contains("Active color mode: WCG"),"wide color gamut distinguished from HDR");
        var hdr=GamingDiagnostics.FormatAdvancedColor(new GamingDiagnostics.AdvancedColorInfo2{Flags=3|16|32,ActiveColorMode=2},true);
        Require(hdr.Contains("HDR support: Yes")&&hdr.Contains("Active color mode: HDR"),"active HDR");
        var hdrInactive=GamingDiagnostics.FormatAdvancedColor(new GamingDiagnostics.AdvancedColorInfo2{Flags=1|16|32|8,ActiveColorMode=0},true);
        Require(hdrInactive.Contains("HDR enabled by user: On")&&hdrInactive.Contains("Active color mode: SDR")&&hdrInactive.Contains("Limited by system policy"),"user preference distinct from active HDR");
        var legacy=GamingDiagnostics.FormatLegacyColor(new GamingDiagnostics.AdvancedColorInfo{Flags=3,BitsPerChannel=8},true);
        Require(legacy.Contains("HDR: unavailable")&&legacy.Contains("Advanced Color enabled: On"),"legacy advanced color does not assert HDR");
        var desktop=GamingDiagnostics.FormatPowerStatus(new GamingDiagnostics.PowerStatus{ACLineStatus=1,BatteryFlag=128,BatteryLifePercent=255},true);
        Require(desktop.Contains("Power source: AC")&&desktop.Contains("No battery"),"system without battery");
        var unknown=GamingDiagnostics.FormatPowerStatus(new GamingDiagnostics.PowerStatus{ACLineStatus=255,BatteryFlag=255,BatteryLifePercent=255,SystemStatusFlag=255},true);
        Require(unknown.Contains("Battery: Unavailable")&&!unknown.Contains("No battery")&&!unknown.Contains("Charging"),"unknown power sentinels");
        var charger=GamingDiagnostics.FormatPowerStatus(new GamingDiagnostics.PowerStatus{ACLineStatus=1,BatteryFlag=8,BatteryLifePercent=41},true);
        Require(charger.Contains("41 %")&&charger.Contains("Charging"),"battery charging");
        bool cancelled=false;
        try{ GamingDiagnostics.Read(true,new CancellationToken(true)); }
        catch(OperationCanceledException){cancelled=true;}
        Require(cancelled,"pre-cancelled diagnostics performs no reads");
        Console.WriteLine("PASS gaming diagnostics ABI, display mode identity, refresh, HDR/WCG, power sentinel and cancellation tests.");
    }
    private static void Require(bool condition,string message)
    { if(!condition) throw new Exception("Gaming diagnostics test: "+message); }
}
