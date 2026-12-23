using System;
using System.IO;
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
            return String.Equals(name,vendor=="NVIDIA"?"NVIDIA Corporation":vendor=="AMD"?"Advanced Micro Devices, Inc.":
                vendor=="Intel"?"Intel Corporation":vendor=="Realtek"?"Realtek Semiconductor Corp.":"",StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(name);
        }
        internal static string Publisher(string file,string vendor){
            var details=new FileDetails{Size=(uint)Marshal.SizeOf(typeof(FileDetails)),Path=file};
            IntPtr memory=Marshal.AllocHGlobal((int)details.Size);
            Marshal.StructureToPtr(details,memory,false);
            try{
                var trust=new TrustData{Size=(uint)Marshal.SizeOf(typeof(TrustData)),Ui=2,Revocation=1,Choice=1,File=memory,Flags=0x80};
                var action=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                if(WinVerifyTrust(new IntPtr(-1),ref action,ref trust)!=0)throw new InvalidDataException("Windows Authenticode validation failed.");
                using(var certificate=new X509Certificate2(X509Certificate.CreateFromSignedFile(file))){
                    string name=certificate.GetNameInfo(X509NameType.SimpleName,false);
                    if(!PublisherAllowed(vendor,name))throw new InvalidDataException("Unexpected publisher: "+name);
                    return certificate.Subject;
                }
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
        internal static bool InfMatches(string inf,string cls){
            Guid guid; uint required;var name=new StringBuilder(256);
            var signer=new Signer{Size=(uint)Marshal.SizeOf(typeof(Signer))};
            return SetupDiGetINFClassW(inf,out guid,name,(uint)name.Capacity,out required) &&
                String.Equals(name.ToString(),cls,StringComparison.OrdinalIgnoreCase) &&
                SetupVerifyInfFileW(inf,IntPtr.Zero,ref signer) && !String.IsNullOrWhiteSpace(signer.Name);
        }
    }
}
