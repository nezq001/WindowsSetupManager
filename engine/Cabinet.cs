using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Wsm
{
    internal static class Cabinet
    {
        private delegate uint Callback(IntPtr context,uint notice,IntPtr first,IntPtr second);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool SetupIterateCabinetW(string cab,uint reserved,Callback callback,IntPtr context);
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct CabinetFile {
            public IntPtr Name; public uint Size,Error; public ushort Date,Time,Attributes;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Target;
        }
        internal static string Destination(string root,string name)
        {
            if(String.IsNullOrEmpty(name)) throw new InvalidDataException("Empty CAB entry.");
            foreach(string part in name.Split('\\')) {
                if(!Regex.IsMatch(part,@"\A[A-Za-z0-9_][A-Za-z0-9_+ ().-]*\z") || part.EndsWith(".") || part.EndsWith(" ") ||
                    Regex.IsMatch(part,@"\A(?:CON|NUL|PRN|AUX|COM[0-9]|LPT[0-9])(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    throw new InvalidDataException("Unsupported CAB path.");
            }
            string path=Path.Combine(root,name);
            if(path.Length>=260) throw new PathTooLongException();
            return path;
        }
        internal static void Extract(string cab,string root)
        {
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            Exception error=null;
            bool ok=SetupIterateCabinetW(cab,0,delegate(IntPtr ignored,uint notice,IntPtr first,IntPtr second){
                try {
                    if(notice==0x12) return 1223; // multi-volume cabinet unsupported
                    if(notice==0x13) return (uint)Marshal.ReadInt32(first,2*IntPtr.Size); // FILEPATHS.Win32Error
                    if(notice!=0x11) return 0;
                    var item=(CabinetFile)Marshal.PtrToStructure(first,typeof(CabinetFile));
                    string path=Destination(root,Marshal.PtrToStringUni(item.Name));
                    total+=item.Size;
                    if(!seen.Add(path) || seen.Count>4096 || total>1024L*1024*1024) throw new InvalidDataException("CAB exceeds package limits.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    char[] target=(path+"\0").ToCharArray();
                    Marshal.Copy(target,0,IntPtr.Add(first,(int)Marshal.OffsetOf(typeof(CabinetFile),"Target")),target.Length);
                    return 1; // FILEOP_DOIT
                } catch(Exception e) {error=e;return 0;} // FILEOP_ABORT
            },IntPtr.Zero);
            if(error!=null) throw new InvalidDataException("CAB extraction refused.",error);
            if(!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
