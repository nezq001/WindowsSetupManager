using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Wsm
{
    public sealed class DriverCandidate
    {
        public string Instance, Name, CurrentInf, Inf, ClassGuid, Provider, Version, Section, CurrentSection;
        public string CurrentVersion, CurrentProvider, CurrentHash, Hash, Signer;
        public uint Rank;
        public int ProblemCode;

        internal DriverCandidate WithOriginalInf(string inf) {
            var copy=(DriverCandidate)MemberwiseClone();
            copy.CurrentInf=inf;
            return copy;
        }
    }

    // Every selectable node is provided by SetupAPI's compatible class-driver list for one present device.
    // Neither a network location nor a caller-provided INF path is accepted by the installation API.
    public static class DriverNative
    {
        private const int Compatible = 2, EndOfList = 259, InsufficientBuffer = 122;
        private static readonly Guid DeviceProperties = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");
        private static readonly Guid DriverProperties = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
        private static readonly string WindowsInf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
        private static readonly string StoreRoot = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");

        [StructLayout(LayoutKind.Sequential)]
        private struct Device { public int Size; public Guid Class; public uint DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Property { public Guid Set; public uint Id; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Driver {
            public int Size, Type; public IntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Description;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Manufacturer;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Provider;
            public System.Runtime.InteropServices.ComTypes.FILETIME Date;
            public ulong Version;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Detail {
            public int Size; public System.Runtime.InteropServices.ComTypes.FILETIME Date;
            public uint Offset, Length; public IntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Section;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Path;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Description;
            public ushort FirstIdChar;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Parameters { public int Size; public uint Rank, Flags; public UIntPtr Private; public uint Reserved; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SignerInfo {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Catalog;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Signer;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Version;
            public uint Score;
        }

        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr classId, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll", SetLastError=true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref Device device);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref Device device, StringBuilder text, int size, out int required);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref Device device, ref Property key, out uint type, byte[] buffer, int size, out int needed, uint flags);
        [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint CM_Locate_DevNodeW(out uint node,string instance,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint CM_Get_DevNode_PropertyW(uint node,ref Property key,out uint type,byte[] data,ref uint size,uint flags);

        // Query the live devnode independently of the SetupAPI enumeration. The WMI
        // signed-driver inventory may still report the previous package after a bind.
        internal static string LiveInf(string instance) {
            uint node,type;
            var key=new Property {Set=DriverProperties,Id=5};
            var data=new byte[1024];
            uint size=(uint)data.Length;
            if(String.IsNullOrWhiteSpace(instance) || CM_Locate_DevNodeW(out node,instance,0)!=0 ||
                CM_Get_DevNode_PropertyW(node,ref key,out type,data,ref size,0)!=0 ||
                type!=18 || size<4 || size>data.Length || size%2!=0 || data[size-1]!=0 || data[size-2]!=0)
                throw new InvalidDataException("Configuration Manager could not verify the active INF.");
            string inf=Encoding.Unicode.GetString(data,0,(int)size-2);
            if(!BaseInf(inf)) throw new InvalidDataException("Invalid active INF name.");
            return inf;
        }
        [DllImport("setupapi.dll", SetLastError=true)] private static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref Device device, int type);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDriverInfoList(IntPtr set, ref Device device, int type);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref Device device, int type, int index, ref Driver driver);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupDiGetDriverInfoDetailW(IntPtr set, ref Device device, ref Driver driver, IntPtr data, int size, out int needed);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupDiGetDriverInstallParamsW(IntPtr set, ref Device device, ref Driver driver, ref Parameters parameters);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupGetInfDriverStoreLocationW(string inf, IntPtr platform, string locale, StringBuilder path, int size, out int required);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupGetInfPublishedNameW(string storeInf, StringBuilder name, int size, out int required);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupDiGetINFClassW(string inf, out Guid id, StringBuilder name, int size, out int required);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool SetupVerifyInfFileW(string inf, IntPtr platform, ref SignerInfo info);
        [DllImport("newdev.dll", ExactSpelling=true, SetLastError=true)]
        private static extern bool DiInstallDevice(IntPtr parent, IntPtr set, ref Device device, ref Driver driver, uint flags, out bool reboot);

        private static bool Equal(string a,string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        private static bool BaseInf(string text) {
            return !String.IsNullOrWhiteSpace(text) && text.Length<=255 && text.IndexOfAny(Path.GetInvalidFileNameChars())<0
                && text.EndsWith(".inf",StringComparison.OrdinalIgnoreCase) && Equal(Path.GetFileName(text),text);
        }
        private static string Digest(string path) {
            using (var stream=File.OpenRead(path))
            using (var hash=SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","");
        }
        private static string Text(IntPtr set,ref Device device,Guid propertySet,uint id) {
            var key=new Property {Set=propertySet,Id=id};
            uint type; int size;
            var buffer=new byte[8192];
            if(!SetupDiGetDevicePropertyW(set,ref device,ref key,out type,buffer,buffer.Length,out size,0) ||
               type!=18 || size<2 || (size%2)!=0) return null;
            return Encoding.Unicode.GetString(buffer,0,size).TrimEnd('\0');
        }
        private static string InstanceId(IntPtr set,ref Device device) {
            var value=new StringBuilder(512); int required;
            if(!SetupDiGetDeviceInstanceIdW(set,ref device,value,value.Capacity,out required)) throw new Win32Exception();
            return value.ToString();
        }
        private static DriverCandidate Snapshot(IntPtr set, ref Device device,string id) {
            string inf=Text(set,ref device,DriverProperties,5);
            if(!BaseInf(inf)) throw new InvalidDataException("Устройство без активного INF / No active INF.");
            string hash=Digest(Path.Combine(WindowsInf,inf));
            string provider=Text(set,ref device,DriverProperties,9);
            string section=Text(set,ref device,DriverProperties,6);
            string version=Text(set,ref device,DriverProperties,3);
            uint status,problem;
            bool known=CM_Get_DevNode_Status(out status,out problem,device.DevInst,0)==0;
            return new DriverCandidate {Instance=id, ClassGuid=device.Class.ToString("D"), Inf=inf, CurrentInf=inf,
                Hash=hash, CurrentHash=hash, Section=section, CurrentSection=section, Version=version, CurrentVersion=version,
                Provider=provider,CurrentProvider=provider,ProblemCode=known?(int)problem:-1,
                Name=Text(set,ref device,DeviceProperties,14)??Text(set,ref device,DeviceProperties,2)??id};
        }
        private sealed class Node { public Driver Driver; public DriverCandidate Data; }
        private static Node NodeFor(IntPtr set, ref Device device, Driver driver, DriverCandidate current) {
            var parameters=new Parameters {Size=Marshal.SizeOf(typeof(Parameters))};
            if(!SetupDiGetDriverInstallParamsW(set,ref device,ref driver,ref parameters)) throw new Win32Exception();
            // DNF_BAD_DRIVER, DNF_OLD_INET_DRIVER, DNF_INET_DRIVER and DNF_ALWAYSEXCLUDEFROMLIST.
            if((parameters.Flags & 0x80c80)!=0) return null;
            int bytes;
            SetupDiGetDriverInfoDetailW(set,ref device,ref driver,IntPtr.Zero,0,out bytes);
            if(Marshal.GetLastWin32Error()!=InsufficientBuffer || bytes<Marshal.SizeOf(typeof(Detail)) || bytes>65536) return null;
            Detail info;
            IntPtr buffer=Marshal.AllocHGlobal(bytes);
            try {
                Marshal.WriteInt32(buffer,Marshal.SizeOf(typeof(Detail)));
                if(!SetupDiGetDriverInfoDetailW(set,ref device,ref driver,buffer,bytes,out bytes)) throw new Win32Exception();
                info=(Detail)Marshal.PtrToStructure(buffer,typeof(Detail));
            } finally { Marshal.FreeHGlobal(buffer); }
            if(String.IsNullOrWhiteSpace(info.Section) || String.IsNullOrWhiteSpace(driver.Provider)) return null;
            var path=new StringBuilder(32768);
            int required;
            if(!SetupGetInfDriverStoreLocationW(info.Path,IntPtr.Zero,null,path,path.Capacity,out required)) return null;
            string stored=Path.GetFullPath(path.ToString());
            if(!Equal(Path.GetDirectoryName(Path.GetDirectoryName(stored)),StoreRoot)) return null;
            var published=new StringBuilder(512);
            if(!SetupGetInfPublishedNameW(stored,published,published.Capacity,out required)) return null;
            string inf=Path.GetFileName(published.ToString());
            if(!BaseInf(inf)) return null;
            string publishedPath=Path.Combine(WindowsInf,inf);
            string nodePath=Path.GetFullPath(info.Path);
            if(!Equal(nodePath,stored) && !Equal(nodePath,publishedPath)) return null;
            Guid classId;
            var className=new StringBuilder(256);
            if(!SetupDiGetINFClassW(stored,out classId,className,className.Capacity,out required) || classId!=device.Class) return null;
            var signer=new SignerInfo {Size=Marshal.SizeOf(typeof(SignerInfo))};
            if(!SetupVerifyInfFileW(stored,IntPtr.Zero,ref signer) || String.IsNullOrWhiteSpace(signer.Signer)) return null;
            string hash=Digest(stored);
            if(!Equal(hash,Digest(publishedPath))) return null;
            var bits=driver.Version;
            var version=new Version((int)(bits>>48),(int)((bits>>32)&65535),(int)((bits>>16)&65535),(int)(bits&65535));
            return new Node { Driver=driver, Data=new DriverCandidate {Instance=current.Instance, Name=current.Name,ClassGuid=current.ClassGuid,
                CurrentInf=current.Inf, CurrentSection=current.Section,CurrentHash=current.Hash,
                CurrentVersion=current.Version,CurrentProvider=current.Provider,ProblemCode=current.ProblemCode,
                Inf=inf,Section=info.Section,Provider=driver.Provider,Version=version.ToString(),Hash=hash,Signer=signer.Signer,Rank=parameters.Rank} };
        }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set,ref Device device,uint property,out uint type,byte[] buffer,uint size,out uint required);
        private static string[] CompatibleIds(IntPtr set,ref Device device) {
            var buffer=new byte[16384]; uint type,required;
            if(!SetupDiGetDeviceRegistryPropertyW(set,ref device,2,out type,buffer,(uint)buffer.Length,out required) ||
                type!=7 || required>buffer.Length || required%2!=0) return new string[0];
            return Encoding.Unicode.GetString(buffer,0,(int)required).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
        }
        private delegate void Visitor(IntPtr set, ref Device device, string instance);
        private static void Visit(string sought, Visitor visitor) {
            if(IntPtr.Size!=8) throw new PlatformNotSupportedException("Windows x64 required.");
            IntPtr set=SetupDiGetClassDevsW(IntPtr.Zero,null,IntPtr.Zero,0x06); // DIGCF_PRESENT | DIGCF_ALLCLASSES
            if(set==new IntPtr(-1)) throw new Win32Exception();
            try {
                var device=new Device {Size=Marshal.SizeOf(typeof(Device))};
                for(int i=0;;i++) {
                    if(!SetupDiEnumDeviceInfo(set,i,ref device)) {
                        if(Marshal.GetLastWin32Error()!=EndOfList) throw new Win32Exception();
                        break;
                    }
                    if(String.IsNullOrEmpty(DriverTicket.ClassName(device.Class.ToString("D")))) continue;
                    string id=InstanceId(set,ref device);
                    if(sought!=null && !Equal(id,sought)) continue;
                    if(DriverTicket.ClassName(device.Class.ToString("D"))=="System" && !DriverTicket.IsChipset(id,CompatibleIds(set,ref device))) continue;
                    visitor(set,ref device,id);
                    if(sought!=null) return;
                }
                if(sought!=null) throw new InvalidOperationException("Устройство отсутствует или класс не поддерживается / Device absent or unsupported.");
            } finally { SetupDiDestroyDeviceInfoList(set); }
        }
        private delegate void NodeVisitor(IntPtr set, ref Device device,DriverCandidate active,List<Node> nodes);
        private static void WithNodes(IntPtr set,ref Device device,string id,NodeVisitor visitor) {
            var active=Snapshot(set,ref device,id);
            if(!SetupDiBuildDriverInfoList(set,ref device,Compatible)) throw new Win32Exception();
            try {
                var nodes=new List<Node>();
                for(int i=0;;i++) {
                    var driver=new Driver {Size=Marshal.SizeOf(typeof(Driver))};
                    if(!SetupDiEnumDriverInfoW(set,ref device,Compatible,i,ref driver)) {
                        if(Marshal.GetLastWin32Error()!=EndOfList) throw new Win32Exception();
                        break;
                    }
                    var node=NodeFor(set,ref device,driver,active);
                    if(node!=null) nodes.Add(node);
                }
                visitor(set,ref device,active,nodes);
            } finally { SetupDiDestroyDriverInfoList(set,ref device,Compatible); }
        }
        private static bool SamePackage(DriverCandidate data,string inf,string section,string version,string provider,string hash) {
            return Equal(data.Inf,inf) && Equal(data.Section,section) && Equal(data.Version,version) && Equal(data.Provider,provider) && Equal(data.Hash,hash);
        }
        // Several Models entries can identify one INF/section for the same device. They describe the
        // same installation only when package metadata and section also agree. Pick its best rank.
        private static IEnumerable<Node> Unambiguous(List<Node> nodes) {
            return nodes.GroupBy(n=>n.Data.Inf,StringComparer.OrdinalIgnoreCase).Where(group=>{
                var first=group.First().Data;
                return group.All(n=>SamePackage(n.Data,first.Inf,first.Section,first.Version,first.Provider,first.Hash));
            }).Select(group=>group.OrderBy(n=>n.Data.Rank).First());
        }
        private static Node ActiveNode(IEnumerable<Node> nodes,DriverCandidate active) {
            return nodes.FirstOrDefault(n=>SamePackage(n.Data,active.Inf,active.Section,active.Version,active.Provider,active.Hash));
        }
        public static DriverCandidate[] List() {
            var entries=new List<DriverCandidate>();
            Visit(null,delegate(IntPtr set,ref Device device,string id) {
                try {
                    WithNodes(set,ref device,id,delegate(IntPtr unused,ref Device d,DriverCandidate active,List<Node> found) {
                        var nodes=Unambiguous(found).ToList();
                        var original=ActiveNode(nodes,active);
                        if(original!=null && active.ProblemCode==0)
                            entries.AddRange(nodes.Where(n=>!Equal(n.Data.Inf,active.Inf) && n.Data.Rank<=original.Data.Rank).Select(n=>n.Data));
                    });
                } catch(InvalidDataException) {} // Includes present devices which do not have an installed INF.
                  catch(FileNotFoundException) {} // Device or package removed during enumeration.
            });
            return entries.ToArray();
        }
        public static DriverCandidate GetActive(string instance) {
            if(String.IsNullOrEmpty(instance)) throw new ArgumentException("instance");
            DriverCandidate result=null;
            Visit(instance,delegate(IntPtr set, ref Device device,string id) { result=Snapshot(set,ref device,id); });
            return result;
        }
        internal static DriverCandidate GetVerifiedOriginal(string instance) {
            DriverCandidate result=null;
            Visit(instance,delegate(IntPtr set,ref Device device,string id) {
                WithNodes(set,ref device,id,delegate(IntPtr devices,ref Device d,DriverCandidate active,List<Node> found) {
                    if(active.ProblemCode!=0 || ActiveNode(Unambiguous(found),active)==null)
                        throw new InvalidOperationException("The original signed driver or device health cannot be verified.");
                    var fresh=Snapshot(devices,ref d,id);
                    if(fresh.ProblemCode!=0 || DriverTicket.OriginalKey(fresh)!=DriverTicket.OriginalKey(active))
                        throw new InvalidOperationException("The original driver changed during verification.");
                    result=fresh;
                });
            });
            return result;
        }
        public static bool Install(DriverCandidate desired) { return Change(desired,false); }
        public static bool Rollback(DriverCandidate selection) { return Change(selection,true); }

        public static void Validate(DriverCandidate selection,bool reverse) {
            ResolveSelection(selection,reverse,null);
        }
        // A missing original is recoverable from backup only while the recorded
        // target is still the active, signed node on the same device.
        internal static bool HasRollbackOriginal(DriverCandidate selection) {
            bool foundOriginal=false;
            Visit(selection.Instance,delegate(IntPtr set,ref Device device,string id) {
                WithNodes(set,ref device,id,delegate(IntPtr devices,ref Device d,DriverCandidate active,List<Node> found) {
                    var nodes=Unambiguous(found).ToList();
                    var target=nodes.SingleOrDefault(n=>SamePackage(n.Data,selection.Inf,selection.Section,selection.Version,selection.Provider,selection.Hash));
                    if(target==null || ActiveNode(nodes,active)!=target || !Equal(active.ClassGuid,selection.ClassGuid) ||
                        !Equal(target.Data.Signer,selection.Signer) || target.Data.Rank!=selection.Rank)
                        throw new InvalidOperationException("Active target driver changed. Rollback stopped.");
                    foundOriginal=nodes.Any(n=>SamePackage(n.Data,selection.CurrentInf,selection.CurrentSection,
                        selection.CurrentVersion,selection.CurrentProvider,selection.CurrentHash));
                });
            });
            return foundOriginal;
        }
        private delegate bool Bind(IntPtr devices, ref Device device, ref Driver driver);
        private static bool Change(DriverCandidate selection,bool reverse) {
            using(var identity=WindowsIdentity.GetCurrent())
                if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new UnauthorizedAccessException();
            return ResolveSelection(selection,reverse,BindDriver);
        }
        private static bool BindDriver(IntPtr devices, ref Device device, ref Driver driver) {
            bool reboot;
            if(!DiInstallDevice(IntPtr.Zero,devices,ref device,ref driver,0,out reboot)) throw new Win32Exception();
            return reboot;
        }
        private static bool ResolveSelection(DriverCandidate selection,bool reverse,Bind bind) {
            if(selection==null || String.IsNullOrWhiteSpace(selection.Instance) || !BaseInf(selection.Inf) ||
                !BaseInf(selection.CurrentInf) || Equal(selection.Inf,selection.CurrentInf)) throw new ArgumentException("Invalid selection.");
            bool reboot=false;
            Visit(selection.Instance,delegate(IntPtr set,ref Device device,string id) {
                WithNodes(set,ref device,id,delegate(IntPtr devices,ref Device d,DriverCandidate active,List<Node> found) {
                    var nodes=Unambiguous(found).ToList();
                    var actual=ActiveNode(nodes,active);
                    var before=nodes.SingleOrDefault(n=>SamePackage(n.Data,selection.CurrentInf,selection.CurrentSection,selection.CurrentVersion,selection.CurrentProvider,selection.CurrentHash));
                    var after=nodes.SingleOrDefault(n=>SamePackage(n.Data,selection.Inf,selection.Section,selection.Version,selection.Provider,selection.Hash));
                    if(actual==null || before==null || after==null || !Equal(active.ClassGuid,selection.ClassGuid) ||
                        !Equal(after.Data.Signer,selection.Signer) || after.Data.Rank!=selection.Rank ||
                        (!reverse && (after.Data.Rank>before.Data.Rank || active.ProblemCode!=0)) || actual!=(reverse?after:before))
                        throw new InvalidOperationException("Пакет или устройство изменилось / Device or package changed. Scan again.");
                    var target=reverse?before:after;
                    // Fresh active check after the potentially slow catalog validation.
                    var latest=Snapshot(devices,ref d,id);
                    if(!SamePackage(latest,active.Inf,active.Section,active.Version,active.Provider,active.Hash))
                        throw new InvalidOperationException("Active driver changed.");
                    if(!reverse && bind!=null) DriverTicket.RequireValidatedBinding(after.Data);
                    if(bind!=null) reboot=bind(devices,ref d,ref target.Driver);
                });
            });
            return reboot;
        }
    }
}
