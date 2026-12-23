using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Wsm
{
    internal static class InfModels
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Context { public IntPtr Inf,CurrentInf; public uint Section,Line; }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern IntPtr SetupOpenInfFileW(string path,string cls,uint style,out uint line);
        [DllImport("setupapi.dll",ExactSpelling=true)]
        private static extern void SetupCloseInfFile(IntPtr inf);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupFindFirstLineW(IntPtr inf,string section,string key,out Context line);
        [DllImport("setupapi.dll",ExactSpelling=true)]
        private static extern bool SetupFindNextLine(ref Context current,out Context next);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupDiGetActualModelsSectionW(ref Context manufacturer,IntPtr platform,StringBuilder name,uint size,out uint needed,IntPtr reserved);
        [DllImport("setupapi.dll",ExactSpelling=true)]
        private static extern uint SetupGetFieldCount(ref Context line);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupGetStringFieldW(ref Context line,uint index,StringBuilder value,uint size,out uint needed);

        internal static bool Supports(string inf,string hardwareId)
        {
            uint line; IntPtr file=SetupOpenInfFileW(inf,null,2,out line);
            if(file==new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try {
                Context manufacturer;
                if(!SetupFindFirstLineW(file,"Manufacturer",null,out manufacturer)) return false;
                var text=new StringBuilder(4096);
                do {
                    uint needed;
                    if(!SetupDiGetActualModelsSectionW(ref manufacturer,IntPtr.Zero,text,(uint)text.Capacity,out needed,IntPtr.Zero)) continue;
                    Context model;
                    if(!SetupFindFirstLineW(file,text.ToString(),null,out model)) continue;
                    do {
                        uint count=SetupGetFieldCount(ref model);
                        for(uint field=2;field<=count;field++) {
                            if(SetupGetStringFieldW(ref model,field,text,(uint)text.Capacity,out needed) &&
                                String.Equals(text.ToString(),hardwareId,StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    } while(SetupFindNextLine(ref model,out model));
                } while(SetupFindNextLine(ref manufacturer,out manufacturer));
                return false;
            } finally {SetupCloseInfFile(file);}
        }
    }
}
