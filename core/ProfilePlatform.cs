using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Wsm
{
    internal enum VisualSetting
    {
        ClientAnimation, MenuAnimation, WindowAnimation, FullWindowDrag, KeyboardCues
    }

    // This interface is also used by the isolated profile tests. Production callers
    // use the Windows API implementation, which never creates or deletes a scheme.
    internal interface IProfilePlatform
    {
        bool ReadVisual(VisualSetting setting);
        void WriteVisual(VisualSetting setting, bool value);
        int ReadStickyKeys();
        void WriteStickyKeys(int flags);
        Guid ActivePowerPlan();
        void RequirePowerPlan(Guid id);
        string PowerPlanName(Guid id);
        void SetPowerPlan(Guid id);
    }

    internal sealed class WindowsProfilePlatform : IProfilePlatform
    {
        internal static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        internal static readonly Guid HighPerformance = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        internal static readonly Guid PowerSaver = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
        private const uint SchemeAccess = 16, ActiveSchemeAccess = 19;
        private const uint NoMoreItems = 259, PersistAndBroadcast = 3;

        // https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-systemparametersinfow
        [StructLayout(LayoutKind.Sequential)]
        private struct AnimationInfo { public uint Size; public int MinAnimate; }

        [DllImport("user32.dll", ExactSpelling=true, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfoW(uint action,uint uiParam,out int value,uint flags);
        [DllImport("user32.dll", ExactSpelling=true, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfoW(uint action,uint uiParam,IntPtr value,uint flags);
        [DllImport("user32.dll", ExactSpelling=true, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfoW(uint action,uint uiParam,ref AnimationInfo value,uint flags);

        // Only SKF_HOTKEYACTIVE may change. Never replay a different accessibility configuration.
        internal const int ShortcutActive = 4;
        [StructLayout(LayoutKind.Sequential)]
        private struct StickyKeys { public uint Size; public int Flags; }
        [DllImport("user32.dll", ExactSpelling=true, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfoW(uint action,uint uiParam,ref StickyKeys value,uint flags);

        public int ReadStickyKeys()
        {
            var info=new StickyKeys {Size=(uint)Marshal.SizeOf(typeof(StickyKeys))};
            if(!SystemParametersInfoW(0x3A,info.Size,ref info,0))throw new Win32Exception();
            if((info.Flags&2)==0)throw new InvalidOperationException("Sticky Keys unavailable / Залипание клавиш недоступно.");
            return info.Flags;
        }

        public void WriteStickyKeys(int flags)
        {
            if((ReadStickyKeys()^flags)!=ShortcutActive)throw new IOException("Sticky Keys changed / Параметры залипания клавиш изменились.");
            var info=new StickyKeys {Size=(uint)Marshal.SizeOf(typeof(StickyKeys)),Flags=flags};
            if(!SystemParametersInfoW(0x3B,info.Size,ref info,PersistAndBroadcast))throw new Win32Exception();
        }

        private static uint VisualAction(VisualSetting setting,bool write)
        {
            switch(setting) {
                case VisualSetting.ClientAnimation:return write?0x1043u:0x1042u;
                case VisualSetting.MenuAnimation:return write?0x1003u:0x1002u;
                case VisualSetting.WindowAnimation:return write?0x49u:0x48u;
                case VisualSetting.FullWindowDrag:return write?0x25u:0x26u;
                case VisualSetting.KeyboardCues:return write?0x100Bu:0x100Au;
                default:throw new ArgumentOutOfRangeException("setting");
            }
        }

        public bool ReadVisual(VisualSetting setting)
        {
            uint action=VisualAction(setting,false);
            if(setting==VisualSetting.WindowAnimation) {
                var info=new AnimationInfo {Size=(uint)Marshal.SizeOf(typeof(AnimationInfo))};
                if(!SystemParametersInfoW(action,info.Size,ref info,0))throw new Win32Exception();
                return info.MinAnimate!=0;
            }
            int value;
            if(!SystemParametersInfoW(action,0,out value,0))throw new Win32Exception();
            return value!=0;
        }

        public void WriteVisual(VisualSetting setting,bool value)
        {
            uint action=VisualAction(setting,true);bool success;
            if(setting==VisualSetting.WindowAnimation) {
                var info=new AnimationInfo {Size=(uint)Marshal.SizeOf(typeof(AnimationInfo)),MinAnimate=value?1:0};
                success=SystemParametersInfoW(action,info.Size,ref info,PersistAndBroadcast);
            } else if(setting==VisualSetting.FullWindowDrag) {
                success=SystemParametersInfoW(action,value?1u:0u,IntPtr.Zero,PersistAndBroadcast);
            } else {
                success=SystemParametersInfoW(action,0,new IntPtr(value?1:0),PersistAndBroadcast);
            }
            if(!success)throw new Win32Exception();
        }

        // https://learn.microsoft.com/windows/win32/power/managing-power-schemes
        // https://learn.microsoft.com/windows/win32/api/powrprof/nf-powrprof-powersettingaccesscheck
        [DllImport("powrprof.dll", ExactSpelling=true)]
        private static extern uint PowerGetActiveScheme(IntPtr root,out IntPtr scheme);
        [DllImport("powrprof.dll", ExactSpelling=true)]
        private static extern uint PowerSetActiveScheme(IntPtr root,ref Guid scheme);
        [DllImport("powrprof.dll", ExactSpelling=true)]
        private static extern uint PowerEnumerate(IntPtr root,IntPtr scheme,IntPtr subgroup,uint access,uint index,[Out] byte[] buffer,ref uint size);
        [DllImport("powrprof.dll", ExactSpelling=true)]
        private static extern uint PowerReadFriendlyName(IntPtr root,ref Guid scheme,IntPtr subgroup,IntPtr setting,[Out] byte[] buffer,ref uint size);
        [DllImport("powrprof.dll", ExactSpelling=true)]
        private static extern uint PowerSettingAccessCheck(uint access,IntPtr scheme);
        [DllImport("powrprof.dll", ExactSpelling=true)]
        private static extern uint PowerSettingAccessCheck(uint access,ref Guid scheme);
        [DllImport("kernel32.dll", ExactSpelling=true)]
        private static extern IntPtr LocalFree(IntPtr memory);

        private static void PowerResult(uint code)
        {
            if(code!=0)throw new Win32Exception(unchecked((int)code));
        }

        public Guid ActivePowerPlan()
        {
            IntPtr memory=IntPtr.Zero;
            try {
                PowerResult(PowerGetActiveScheme(IntPtr.Zero,out memory));
                if(memory==IntPtr.Zero)throw new InvalidDataException("Active power plan is unavailable.");
                Guid id=(Guid)Marshal.PtrToStructure(memory,typeof(Guid));
                if(id==Guid.Empty)throw new InvalidDataException("Active power plan is invalid.");
                return id;
            } finally {if(memory!=IntPtr.Zero)LocalFree(memory);}
        }

        internal static Guid[] EnumeratePowerPlans()
        {
            var plans=new List<Guid>();
            for(uint i=0;i<1024;i++){
                var data=new byte[16];uint size=(uint)data.Length;
                uint result=PowerEnumerate(IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,SchemeAccess,i,data,ref size);
                if(result==NoMoreItems)return plans.ToArray();
                PowerResult(result);
                if(size!=16)throw new InvalidDataException("Invalid power plan identifier.");
                Guid id=new Guid(data);
                if(id==Guid.Empty||plans.Contains(id))throw new InvalidDataException("Invalid power plan inventory.");
                plans.Add(id);
            }
            throw new InvalidDataException("Power plan inventory exceeds the supported size.");
        }

        public void RequirePowerPlan(Guid id)
        {
            if(!EnumeratePowerPlans().Contains(id))throw new InvalidOperationException("This power plan is not installed / План питания отсутствует.");
            PowerResult(PowerSettingAccessCheck(ActiveSchemeAccess,IntPtr.Zero));
            PowerResult(PowerSettingAccessCheck(SchemeAccess,ref id));
        }

        public string PowerPlanName(Guid id)
        {
            uint size=0;
            uint result=PowerReadFriendlyName(IntPtr.Zero,ref id,IntPtr.Zero,IntPtr.Zero,null,ref size);
            if((result!=0&&result!=234)||size<2||size>4096||(size%2)!=0)return id.ToString("D");
            var data=new byte[size];
            if(PowerReadFriendlyName(IntPtr.Zero,ref id,IntPtr.Zero,IntPtr.Zero,data,ref size)!=0||size>data.Length||(size%2)!=0)
                return id.ToString("D");
            string name=Encoding.Unicode.GetString(data,0,(int)size).TrimEnd('\0');
            return String.IsNullOrWhiteSpace(name)||name.Any(Char.IsControl)?id.ToString("D"):name;
        }

        public void SetPowerPlan(Guid id)
        {
            RequirePowerPlan(id);
            PowerResult(PowerSetActiveScheme(IntPtr.Zero,ref id));
        }
    }
}
