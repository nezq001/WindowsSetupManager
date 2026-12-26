using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Wsm
{
    internal sealed class PreparedDriver
    {
        internal string Inf,Hash;
    }

    // Input is the immutable identity of an offer, never a file path, URL or command.
    internal static class DriverStage
    {
        private static readonly SecurityIdentifier AdminSid=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
        private static readonly SecurityIdentifier SystemSid=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
        private static string StageRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"WindowsSetupManager.DriverStage"); } }
        internal static bool ValidOffer(string key)
        {
            return DriverMixedBatch.ValidWua(key);
        }

        internal static bool TargetMatches(string instance,string hardwareId,string deviceClass,string actualInstance,string actualClass,
            string[] hardwareIds,string[] compatibleIds)
        {
            if(String.IsNullOrWhiteSpace(actualInstance) || String.IsNullOrWhiteSpace(hardwareId) || !DriverTicket.CanStageClass(deviceClass) ||
                !String.Equals(actualClass,deviceClass,StringComparison.OrdinalIgnoreCase) ||
                (instance!=null && !String.Equals(instance,actualInstance,StringComparison.OrdinalIgnoreCase))) return false;
            if(String.Equals(deviceClass,"System",StringComparison.OrdinalIgnoreCase) && !DriverTicket.IsChipset(actualInstance,compatibleIds??new string[0])) return false;
            return (hardwareIds??new string[0]).Concat(compatibleIds??new string[0]).Contains(hardwareId,StringComparer.OrdinalIgnoreCase);
        }

        private static void RequireInstance(string instance)
        {
            if(String.IsNullOrWhiteSpace(instance)||instance.Length>512||instance.Any(Char.IsControl))
                throw new ArgumentException("Invalid device instance.");
        }

        private static bool Present(string instance,string hardwareId,string deviceClass)
        {
            using(var query=new ManagementObjectSearcher(@"root\cimv2","SELECT DeviceID,HardwareID,CompatibleID,PNPClass FROM Win32_PnPEntity WHERE Present=True"))
            using(var devices=query.Get())
                foreach(ManagementObject device in devices) using(device) {
                    if(TargetMatches(instance,hardwareId,deviceClass,device["DeviceID"] as string,device["PNPClass"] as string,
                        device["HardwareID"] as string[],device["CompatibleID"] as string[]))return true;
                }
            return false;
        }

        private static object NewSession()
        {
            dynamic session=Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session",true));
            session.ClientApplicationID="Winluma Driver Center";
            return (object)session;
        }

        private static object FindOffer(object sessionObject,string key,string instance,out string cls,out string hw)
        {
            if(!ValidOffer(key)) throw new ArgumentException("Invalid update identity.");
            var parts=key.Split('.');
            dynamic session=sessionObject;
            dynamic search=session.CreateUpdateSearcher();
            string criteria="IsInstalled=0 and IsHidden=0 and Type='Driver' and UpdateID='"+parts[0]+"' and RevisionNumber="+parts[1];
            dynamic result=search.Search(criteria);
            if((int)result.ResultCode!=2 || (int)result.Updates.Count!=1) throw new InvalidOperationException("Windows Update: предложение изменилось / offer changed.");
            dynamic offer=result.Updates.Item(0);
            if((int)offer.Type!=2 || (bool)offer.IsInstalled || (bool)offer.IsHidden ||
                !String.Equals((string)offer.Identity.UpdateID,parts[0],StringComparison.OrdinalIgnoreCase) ||
                (int)offer.Identity.RevisionNumber!=Int32.Parse(parts[1],CultureInfo.InvariantCulture) || (int)offer.BundledUpdates.Count!=0)
                throw new InvalidOperationException("Неподдерживаемый пакет / unsupported driver package.");
            cls=(string)offer.DriverClass; hw=(string)offer.DriverHardwareID;
            if(!Present(instance,hw,cls))throw new InvalidOperationException("Пакет несовместим с выбранным устройством / update does not match the selected device.");
            return (object)offer;
        }

        internal static string DescribeSelected(string key,string instance)
        {
            RequireInstance(instance);
            if(!ValidOffer(key))throw new ArgumentException("Invalid update identity.");
            string cls,hw;
            dynamic offer=FindOffer(NewSession(),key,instance,out cls,out hw);
            return (string)offer.Title+"\n"+hw+"\n"+key;
        }

        internal static PreparedDriver StageSelected(string key,string instance)
        {
            RequireInstance(instance);
            return Stage(key,instance,false);
        }

        internal static void Run(string key)
        {
            Stage(key,null,true);
        }

        private static PreparedDriver Stage(string key,string instance,bool confirm)
        {
            if(!ValidOffer(key))throw new ArgumentException("Invalid update identity.");
            string cls,hw;
            object sessionObject=NewSession();
            dynamic session=sessionObject;
            dynamic offer=FindOffer(sessionObject,key,instance,out cls,out hw);
            if(confirm)DriverHost.Confirm(DriverHost.T("Скачать это предложение Windows Update и добавить пакет в Driver Store?",
                "Download this Windows Update offer and stage its package in Driver Store?")+"\n\n"+(string)offer.Title+"\n"+hw+"\n"+key+"\n\n"+
                DriverHost.T("Пакет останется в Driver Store. Привязка и запись для отката не создаются.","Staging leaves the package in Driver Store. It creates no binding or rollback record."));
            if(!(bool)offer.EulaAccepted) {
                string terms=(string)offer.EulaText;
                if(String.IsNullOrWhiteSpace(terms) || !AcceptTerms((string)offer.Title,terms)) throw new OperationCanceledException();
                offer.AcceptEula();
                if(!(bool)offer.EulaAccepted)throw new InvalidOperationException("Windows Update EULA acceptance failed.");
            }
            if(!(bool)offer.IsDownloaded) {
                dynamic collection=Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl",true));
                collection.Add(offer);
                dynamic downloader=session.CreateUpdateDownloader(); downloader.Updates=collection;
                dynamic downloaded=downloader.Download();
                if((int)downloaded.ResultCode!=2 || (int)downloaded.GetUpdateResult(0).ResultCode!=2 || !(bool)offer.IsDownloaded)
                    throw new IOException("Windows Update download failed.");
            }
            string work=Path.Combine(WorkspaceRoot(),"wua-"+Guid.NewGuid().ToString("N"));
            DriverBackup.NewDirectory(work,true);
            PreparedDriver prepared=null;
            try {
                offer.CopyFromCache(work,false);
                string[] cabs=VerifyTree(work).Where(p=>String.Equals(Path.GetExtension(p),".cab",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(cabs.Length>32)throw new InvalidDataException("Driver package cabinet count limit.");
                foreach(string cab in cabs){
                    string dest=Path.Combine(work,Guid.NewGuid().ToString("N"));
                    DriverBackup.NewDirectory(dest,true);
                    Cabinet.Extract(cab,dest);
                    VerifyTree(work);
                }
                string inf=VerifyPackage(work,cls,hw);
                if(!Present(instance,hw,cls)) throw new InvalidOperationException("Device no longer present or compatible.");
                prepared=PublishVerifiedInf(inf);
                return prepared;
            } finally {
                try {VerifyTree(work);Directory.Delete(work,true);}
                catch(Exception ex){
                    // Preserve the original error if the preparation itself failed.
                    // Unsafe or inaccessible files are left in the protected workspace.
                    if(prepared!=null)throw new IOException("Driver package cleanup failed: "+work,ex);
                }
            }
        }

        internal static string WorkspaceRoot()
        {
            string root=StageRoot;
            DriverBackup.TrustedParent(Path.GetDirectoryName(root));
            DriverBackup.NewDirectory(root,true,true);
            return root;
        }

        private static bool TrustedOwner(IdentityReference owner)
        {
            return AdminSid.Equals(owner)||SystemSid.Equals(owner);
        }

        // Cache extraction may create children with inherited ACLs. Verify the owner
        // and effective allow rules before interpreting or staging any of its content.
        internal static string[] VerifyTree(string work)
        {
            DriverBackup.VerifyProtection(work,true);
            var dirs=new Stack<string>();dirs.Push(work);
            var files=new List<string>();long size=0;int count=0;
            while(dirs.Count!=0){
                foreach(string path in Directory.GetFileSystemEntries(dirs.Pop())){
                    if(++count>12000)throw new InvalidDataException("Driver package file count limit.");
                    var flags=File.GetAttributes(path);
                    if((flags&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Unexpected driver package link.");
                    bool directory=(flags&FileAttributes.Directory)!=0;
                    FileSystemSecurity acl=directory?(FileSystemSecurity)Directory.GetAccessControl(path,AccessControlSections.Access|AccessControlSections.Owner):
                        File.GetAccessControl(path,AccessControlSections.Access|AccessControlSections.Owner);
                    var allow=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                        .Where(rule=>rule.AccessControlType==AccessControlType.Allow).ToArray();
                    if(!TrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)))||allow.Any(rule=>!TrustedOwner(rule.IdentityReference))||
                        !allow.Any(rule=>AdminSid.Equals(rule.IdentityReference))||!allow.Any(rule=>SystemSid.Equals(rule.IdentityReference)))
                        throw new InvalidDataException("Unsafe driver package permissions.");
                    if(directory){dirs.Push(path);continue;}
                    using(var file=DriverBackup.OpenRegular(path,true))size=checked(size+file.Length);
                    if(size>8L*1024*1024*1024)throw new InvalidDataException("Driver package size limit.");
                    files.Add(path);
                }
            }
            return files.ToArray();
        }

        private static string FullInf(string path)
        {
            if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path))throw new InvalidDataException("Absolute INF path required.");
            string full=Path.GetFullPath(path);
            if(full.Length>=260||full.Length<4||!Char.IsLetter(full[0])||full[1]!=':'||full[2]!='\\'||!String.Equals(full,path,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(Path.GetExtension(full),".inf",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(full).IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new InvalidDataException("Invalid INF path.");
            return full;
        }

        private static string DigestInf(string path,bool unique)
        {
            using(var input=DriverBackup.OpenRegular(path,unique))
            using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(input)).Replace("-","");
        }

        // The callers independently verify the INF in a protected broker workspace.
        // SetupAPI publishes it without binding a device and returns its exact name.
        internal static PreparedDriver PublishVerifiedInf(string inf)
        {
            string source=FullInf(inf);
            bool backup=source.StartsWith(DriverBatch.BackupRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
            string root=backup?DriverBatch.BackupRoot:StageRoot;
            if(!source.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("INF must be in the protected driver staging workspace.");
            DriverBackup.TrustedParent(Path.GetDirectoryName(source));
            DriverBackup.VerifyProtection(root,true);
            if(backup){
                for(string dir=Path.GetDirectoryName(source);!String.Equals(dir,root,StringComparison.OrdinalIgnoreCase);dir=Path.GetDirectoryName(dir))
                    DriverBackup.VerifyProtection(dir,true);
                DriverBackup.VerifyProtection(source,false);
            }
            string hash=DigestInf(source,true);
            var published=new StringBuilder(32768); uint required;
            if(!SetupCopyOEMInfW(source,null,1,0,published,(uint)published.Capacity,out required,IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Windows could not stage the verified driver package.");
            string destination=FullInf(published.ToString());
            string windowsInf=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF");
            if(!String.Equals(Path.GetDirectoryName(destination),windowsInf,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(DigestInf(destination,false),hash,StringComparison.Ordinal))
                throw new InvalidDataException("Published INF differs from the verified package.");
            var store=new StringBuilder(32768);
            if(!SetupGetInfDriverStoreLocationW(destination,IntPtr.Zero,null,store,(uint)store.Capacity,out required))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Published INF is not in Driver Store.");
            string stored=FullInf(store.ToString());
            if(!String.Equals(Path.GetDirectoryName(Path.GetDirectoryName(stored)),Path.Combine(Environment.SystemDirectory,"DriverStore","FileRepository"),StringComparison.OrdinalIgnoreCase)||
                !String.Equals(DigestInf(stored,false),hash,StringComparison.Ordinal))
                throw new InvalidDataException("Driver Store INF differs from the verified package.");
            return new PreparedDriver{Inf=Path.GetFileName(destination),Hash=hash};
        }
        internal static string VerifyPackage(string work,string cls,string hardwareId)
        {
            string[] infs=Directory.GetFiles(work,"*.inf",SearchOption.AllDirectories);
            if(infs.Length!=1) throw new InvalidDataException("Требуется один INF / expected one INF in this driver package.");
            string inf=infs[0];
            var className=new StringBuilder(256);
            Guid classId; uint size;
            if(!SetupDiGetINFClassW(inf,out classId,className,(uint)className.Capacity,out size) ||
               !String.Equals(className.ToString(),cls,StringComparison.OrdinalIgnoreCase) || !AllowedClassId(classId))
                throw new InvalidDataException("INF class differs from the approved offer.");
            var signer=new Signer(); signer.Size=Marshal.SizeOf(typeof(Signer));
            if(!SetupVerifyInfFileW(inf,IntPtr.Zero,ref signer) || String.IsNullOrWhiteSpace(signer.SignerName))
                throw new InvalidDataException("Windows could not verify the INF catalog signature.");
            if(!InfModels.Supports(inf,hardwareId)) throw new InvalidDataException("Hardware ID missing in the INF model section for this Windows version.");
            return inf;
        }
        private static bool AcceptTerms(string title,string terms)
        {
            using(var form=new System.Windows.Forms.Form {Text="Windows Update • "+title, Width=650,Height=460,StartPosition=System.Windows.Forms.FormStartPosition.CenterScreen}){
                var body=new System.Windows.Forms.TextBox {Multiline=true,ReadOnly=true,Text=terms, Dock=System.Windows.Forms.DockStyle.Fill,ScrollBars=System.Windows.Forms.ScrollBars.Vertical};
                var accept=new System.Windows.Forms.Button {Text=DriverHost.T("Принимаю","Accept"),Dock=System.Windows.Forms.DockStyle.Bottom,DialogResult=System.Windows.Forms.DialogResult.Yes};
                var cancel=new System.Windows.Forms.Button {Text=DriverHost.T("Отмена","Cancel"),Dock=System.Windows.Forms.DockStyle.Bottom,DialogResult=System.Windows.Forms.DialogResult.Cancel};
                form.Controls.Add(body);form.Controls.Add(accept);form.Controls.Add(cancel);form.CancelButton=cancel;
                return form.ShowDialog()==System.Windows.Forms.DialogResult.Yes;
            }
        }
        private static bool AllowedClassId(Guid g)
        {
            return DriverTicket.CanStageClass(DriverTicket.ClassName(g.ToString("D")));
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Signer {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Catalog;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string SignerName;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Version;
            public uint Score;
        }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupDiGetINFClassW(string file,out Guid id,StringBuilder name,uint capacity,out uint required);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupVerifyInfFileW(string file,IntPtr platform,ref Signer info);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool SetupCopyOEMInfW(string source,string media,uint mediaType,uint style,StringBuilder destination,uint capacity,out uint required,IntPtr component);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool SetupGetInfDriverStoreLocationW(string inf,IntPtr platform,string locale,StringBuilder path,uint capacity,out uint required);
    }
}
