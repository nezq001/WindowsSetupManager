using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Wsm
{
    internal static class VendorSignature
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct FileDetails {
            public uint Size;
            [MarshalAs(UnmanagedType.LPWStr)] public string Path;
            public IntPtr File,Subject;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData {
            public uint Size; public IntPtr Policy,Sip; public uint Ui,Revocation,Choice;
            public IntPtr File;public uint State;public IntPtr StateData,Url;public uint Flags,Context;
        }
        [DllImport("wintrust.dll",ExactSpelling=true)]
        private static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
        internal static bool PublisherAllowed(string vendor,string name){
            if(vendor=="AMD"&&String.Equals(name,"Advanced Micro Devices",StringComparison.OrdinalIgnoreCase))return true;
            return String.Equals(name,vendor=="NVIDIA"?"NVIDIA Corporation":vendor=="AMD"?"Advanced Micro Devices, Inc.":
                vendor=="Intel"?"Intel Corporation":vendor=="Realtek"?"Realtek Semiconductor Corp.":"",StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(name);
        }
        internal static string Publisher(string file,string vendor){
            using(var certificate=VerifiedCertificate(file)){
                string name=certificate.GetNameInfo(X509NameType.SimpleName,false);
                if(!PublisherAllowed(vendor,name))throw new InvalidDataException("Unexpected publisher: "+name);
                return certificate.Subject;
            }
        }
        internal static X509Certificate2 VerifiedCertificate(string file){
            var details=new FileDetails{Size=(uint)Marshal.SizeOf(typeof(FileDetails)),Path=file};
            IntPtr memory=Marshal.AllocHGlobal((int)details.Size);
            Marshal.StructureToPtr(details,memory,false);
            try{
                var trust=new TrustData{Size=(uint)Marshal.SizeOf(typeof(TrustData)),Ui=2,Revocation=1,Choice=1,File=memory,Flags=0x80};
                var action=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                if(WinVerifyTrust(new IntPtr(-1),ref action,ref trust)!=0)throw new InvalidDataException("Windows Authenticode validation failed.");
                using(var signed=X509Certificate.CreateFromSignedFile(file))return new X509Certificate2(signed);
            }finally{Marshal.DestroyStructure(memory,typeof(FileDetails));Marshal.FreeHGlobal(memory);}
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Signer {
            public uint Size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Catalog;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Version;
            public uint Score;
        }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupDiGetINFClassW(string inf,out Guid id,StringBuilder name,uint capacity,out uint required);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupVerifyInfFileW(string inf,IntPtr platform,ref Signer info);
        // Manufacturer package admission is narrower than the general Windows Update
        // classes. Never authorize a device solely by its display name or provider.
        internal static bool ClassAllowed(string vendor,string cls){
            if(vendor=="NVIDIA"||vendor=="AMD")return String.Equals(cls,"Display",StringComparison.OrdinalIgnoreCase);
            if(vendor=="Intel")return new[]{"Display","Net","System"}.Contains(cls,StringComparer.OrdinalIgnoreCase);
            if(vendor=="VirtIO")return String.Equals(cls,"Net",StringComparison.OrdinalIgnoreCase);
            if(vendor=="Realtek")return new[]{"Net","Media"}.Contains(cls,StringComparer.OrdinalIgnoreCase);
            return false;
        }
        internal static bool HardwareVendorMatches(string vendor,string hardwareId){
            if(String.IsNullOrWhiteSpace(hardwareId))return false;
            if(vendor=="VirtIO")return Regex.IsMatch(hardwareId,@"\APCI\\VEN_1AF4&DEV_1041&SUBSYS_11001AF4(?:&REV_01(?:\\[^\\]+)?)?\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            string pciVendor=vendor=="NVIDIA"?"10DE":vendor=="AMD"?"1002":vendor=="Intel"?"8086":vendor=="Realtek"?"10EC":null;
            if(pciVendor==null)return false;
            var options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
            if(Regex.IsMatch(hardwareId,@"\APCI\\VEN_"+pciVendor+@"&DEV_[0-9A-F]{4}(?:&|\\|\z)",options))return true;
            return vendor=="Realtek" &&
                (Regex.IsMatch(hardwareId,@"\AUSB\\VID_0BDA&PID_[0-9A-F]{4}(?:&|\\|\z)",options) ||
                 Regex.IsMatch(hardwareId,@"\A(?:HDAUDIO|INTELAUDIO)\\FUNC_01&VEN_10EC&DEV_[0-9A-F]{4}(?:&|\\|\z)",options));
        }
        internal static bool DeviceAllowed(string vendor,string cls,string instance,string[] hardwareIds,string[] compatibleIds){
            if(!ClassAllowed(vendor,cls)||!HardwareVendorMatches(vendor,instance)||
               !(hardwareIds??new string[0]).Any(id=>HardwareVendorMatches(vendor,id)))return false;
            if(vendor=="VirtIO"){
                const string model=@"PCI\VEN_1AF4&DEV_1041&SUBSYS_11001AF4&REV_01";
                return instance.StartsWith(model+@"\",StringComparison.OrdinalIgnoreCase)&&hardwareIds.Contains(model,StringComparer.OrdinalIgnoreCase);
            }
            return !String.Equals(cls,"System",StringComparison.OrdinalIgnoreCase) ||
                DriverTicket.IsChipset(instance,compatibleIds??new string[0]);
        }
        internal static bool ProviderAllowed(string vendor,string provider){
            if(String.IsNullOrWhiteSpace(provider))return false;
            string[] names=vendor=="NVIDIA"?new[]{"NVIDIA","NVIDIA Corporation"}:
                vendor=="AMD"?new[]{"AMD","Advanced Micro Devices","Advanced Micro Devices, Inc.","Advanced Micro Devices Inc.","ATI Technologies Inc."}:
                vendor=="VirtIO"?new[]{"Red Hat, Inc."}:
                vendor=="Intel"?new[]{"Intel","Intel Corporation","Intel Corp.","Intel(R) Corporation","Intel(R)"}:
                vendor=="Realtek"?new[]{"Realtek","Realtek Semiconductor Corp.","Realtek Semiconductor Corp","Realtek Semiconductor Corporation"}:new string[0];
            return Array.Exists(names,name=>String.Equals(name,provider.Trim(),StringComparison.OrdinalIgnoreCase));
        }
        internal static bool DisplayProviderAllowed(string vendor,string provider){return ProviderAllowed(vendor,provider);}
        internal static bool DisplayInfMatches(string inf,string vendor){return VendorInfMatches(inf,vendor,"Display");}
        internal static bool VendorInfMatches(string inf,string vendor,string cls){
            if(!ClassAllowed(vendor,cls))return false;
            Guid guid;uint required;var name=new StringBuilder(256);
            var signer=new Signer{Size=(uint)Marshal.SizeOf(typeof(Signer))};
            return SetupDiGetINFClassW(inf,out guid,name,(uint)name.Capacity,out required) &&
                String.Equals(name.ToString(),cls,StringComparison.OrdinalIgnoreCase) &&
                String.Equals(DriverTicket.ClassName(guid.ToString("D")),cls,StringComparison.OrdinalIgnoreCase) &&
                SetupVerifyInfFileW(inf,IntPtr.Zero,ref signer) && !String.IsNullOrWhiteSpace(signer.Name) &&
                ProviderAllowed(vendor,InfModels.VersionField(inf,"Provider",1));
        }
        internal static bool InfMatches(string inf,string cls){
            Guid guid; uint required;var name=new StringBuilder(256);
            var signer=new Signer{Size=(uint)Marshal.SizeOf(typeof(Signer))};
            return SetupDiGetINFClassW(inf,out guid,name,(uint)name.Capacity,out required) &&
                String.Equals(name.ToString(),cls,StringComparison.OrdinalIgnoreCase) &&
                SetupVerifyInfFileW(inf,IntPtr.Zero,ref signer) && !String.IsNullOrWhiteSpace(signer.Name);
        }
    }
}
