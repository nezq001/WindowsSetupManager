using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Wsm
{
    public static class GamingDiagnostics
    {
        public static string Read(bool en) { return Read(en,CancellationToken.None); }
        public static string Read(bool en,CancellationToken cancellation)
        { return SystemEngine.ReadGamingDiagnostics(en,cancellation); }

        // Connecting and configuring displays (CCD) describes the active desktop paths.
        // All declarations match the Win32 SDK wingdi.h structures and use read APIs only.
        private const uint ActivePaths=0x2,VirtualModeAware=0x10,VirtualRefreshAware=0x40;
        private const uint PathActive=0x1,PathVirtualMode=0x8,PathBoostRefresh=0x10;
        private const int InsufficientBuffer=122,InvalidParameter=87,NotSupported=50;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Luid
        {
            public uint LowPart;
            public int HighPart;
            public bool Same(Luid other) { return LowPart==other.LowPart && HighPart==other.HighPart; }
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Rational
        {
            public uint Numerator,Denominator;
            public double? Hertz { get { return Numerator==0 || Denominator==0 ? (double?)null : (double)Numerator/Denominator; } }
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Size2D { public uint Width,Height; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct SourceMode { public uint Width,Height,PixelFormat; public int X,Y; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct VideoSignal
        {
            public ulong PixelRate;
            public Rational HSync,VSync;
            public Size2D ActiveSize,TotalSize;
            public uint VideoStandard,ScanLineOrdering;
        }
        [StructLayout(LayoutKind.Explicit,Size=64)]
        internal struct ModeInfo
        {
            [FieldOffset(0)] public uint InfoType;
            [FieldOffset(4)] public uint Id;
            [FieldOffset(8)] public Luid Adapter;
            [FieldOffset(16)] public SourceMode Source;
            [FieldOffset(16)] public VideoSignal Target;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct PathSource
        {
            public Luid Adapter;
            public uint Id,ModeIndex,StatusFlags;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct PathTarget
        {
            public Luid Adapter;
            public uint Id,ModeIndex,Technology,Rotation,Scaling;
            public Rational RefreshRate;
            public uint ScanLineOrdering;
            public int TargetAvailable;
            public uint StatusFlags;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct DisplayPath { public PathSource Source; public PathTarget Target; public uint Flags; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct InfoHeader
        {
            public uint Type,Size;
            public Luid Adapter;
            public uint Id;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct TargetName
        {
            public InfoHeader Header;
            public uint Flags,OutputTechnology;
            public ushort EdidManufacturerId,EdidProductCodeId;
            public uint ConnectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string FriendlyName;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string DevicePath;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct AdvancedColorInfo
        { public InfoHeader Header; public uint Flags,ColorEncoding,BitsPerChannel; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct AdvancedColorInfo2
        { public InfoHeader Header; public uint Flags,ColorEncoding,BitsPerChannel,ActiveColorMode; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct PowerStatus
        {
            public byte ACLineStatus,BatteryFlag,BatteryLifePercent,SystemStatusFlag;
            public uint BatteryLifeTime,BatteryFullLifeTime;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern int QueryDisplayConfig(uint flags,ref uint pathCount,[Out] DisplayPath[] paths,
            ref uint modeCount,[Out] ModeInfo[] modes,IntPtr topology);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll",EntryPoint="DisplayConfigGetDeviceInfo",ExactSpelling=true)]
        private static extern int GetTargetName(ref TargetName info);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll",EntryPoint="DisplayConfigGetDeviceInfo",ExactSpelling=true)]
        private static extern int GetAdvancedColor(ref AdvancedColorInfo info);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("user32.dll",EntryPoint="DisplayConfigGetDeviceInfo",ExactSpelling=true)]
        private static extern int GetAdvancedColor2(ref AdvancedColorInfo2 info);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemPowerStatus(out PowerStatus status);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("powrprof.dll",ExactSpelling=true)]
        private static extern uint PowerGetActiveScheme(IntPtr root,out IntPtr scheme);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("powrprof.dll",ExactSpelling=true)]
        private static extern uint PowerReadFriendlyName(IntPtr root,ref Guid scheme,IntPtr subgroup,IntPtr setting,
            [Out] byte[] name,ref uint size);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("powrprof.dll",ExactSpelling=true)]
        private static extern uint PowerReadACValueIndex(IntPtr root,ref Guid scheme,ref Guid subgroup,ref Guid setting,out uint value);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("powrprof.dll",ExactSpelling=true)]
        private static extern uint PowerReadDCValueIndex(IntPtr root,ref Guid scheme,ref Guid subgroup,ref Guid setting,out uint value);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern IntPtr LocalFree(IntPtr handle);

        private static string T(bool en,string ru,string english) { return en?english:ru; }
        private static string Unknown(bool en) { return T(en,"Недоступно","Unavailable"); }
        private static string YesNo(bool value,bool en) { return value?T(en,"Да","Yes"):T(en,"Нет","No"); }
        private static string OnOff(bool value,bool en) { return value?T(en,"Вкл.","On"):T(en,"Выкл.","Off"); }
        private static string Rate(Rational value,bool en)
        { return value.Hertz.HasValue ? value.Hertz.Value.ToString("0.##",CultureInfo.CurrentCulture)+T(en," Гц"," Hz") : Unknown(en); }
        private static string Resolution(uint width,uint height,bool en)
        { return width>0 && height>0 ? width+" × "+height : Unknown(en); }
        private static string Error(int code,bool en) { return Unknown(en)+" (Win32 "+code.ToString(CultureInfo.InvariantCulture)+")"; }

        // In virtual-aware paths the mode index occupies the upper 16 bits of the union.
        internal static uint ModeIndex(uint value,uint pathFlags,bool virtualAware)
        { return virtualAware && (pathFlags&PathVirtualMode)!=0 ? value>>16 : value; }
        internal static ModeInfo? FindMode(ModeInfo[] modes,uint index,uint type,uint id,Luid adapter)
        {
            if(index>=modes.Length) return null;
            var mode=modes[index];
            return mode.InfoType==type && mode.Id==id && mode.Adapter.Same(adapter) ? (ModeInfo?)mode : null;
        }
        private static bool TryPaths(uint flags,out DisplayPath[] paths,out ModeInfo[] modes,out int error)
        {
            paths=new DisplayPath[0];modes=new ModeInfo[0];
            for(int attempt=0;attempt<3;attempt++)
            {
                uint pathCount,modeCount;
                error=GetDisplayConfigBufferSizes(flags,out pathCount,out modeCount);
                if(error!=0) return false;
                if(pathCount>4096 || modeCount>16384) throw new InvalidOperationException("Unexpected display configuration size.");
                if(pathCount==0) return true;
                var p=new DisplayPath[pathCount];var m=new ModeInfo[Math.Max(modeCount,1)];
                error=QueryDisplayConfig(flags,ref pathCount,p,ref modeCount,m,IntPtr.Zero);
                if(error==InsufficientBuffer) continue;
                if(error!=0) return false;
                if(pathCount>p.Length || modeCount>m.Length) throw new InvalidOperationException("Unexpected display configuration count.");
                paths=p.Take((int)pathCount).ToArray();modes=m.Take((int)modeCount).ToArray();return true;
            }
            error=InsufficientBuffer;return false;
        }
        private static InfoHeader Header<TInfo>(uint type,PathTarget target)
        { return new InfoHeader{Type=type,Size=(uint)Marshal.SizeOf(typeof(TInfo)),Adapter=target.Adapter,Id=target.Id}; }

        internal static string FormatAdvancedColor(AdvancedColorInfo2 info,bool en)
        {
            string mode=info.ActiveColorMode==0?"SDR":info.ActiveColorMode==1?"WCG":info.ActiveColorMode==2?"HDR":Unknown(en);
            return T(en,"Поддержка HDR: ","HDR support: ")+YesNo((info.Flags&0x10)!=0,en)+" • "+
                T(en,"HDR выбран в Windows: ","HDR enabled by user: ")+OnOff((info.Flags&0x20)!=0,en)+" • "+
                T(en,"Активный цветовой режим: ","Active color mode: ")+mode+BitDepth(info.BitsPerChannel,en)+
                ((info.Flags&0x8)!=0?" • "+T(en,"Ограничено политикой системы","Limited by system policy"):"");
        }
        internal static string FormatLegacyColor(AdvancedColorInfo info,bool en)
        {
            return T(en,"Расширенный цвет (Advanced Color): ","Advanced Color support: ")+YesNo((info.Flags&1)!=0,en)+" • "+
                T(en,"Расширенный цвет включён: ","Advanced Color enabled: ")+OnOff((info.Flags&2)!=0,en)+BitDepth(info.BitsPerChannel,en)+
                "; "+T(en,"HDR: недоступно (API не различает HDR и WCG).","HDR: unavailable (API does not distinguish HDR from WCG).");
        }
        private static string BitDepth(uint bits,bool en)
        { return bits>0 && bits<=64 ? " • "+bits+T(en," бит/канал"," bits/channel") : ""; }
        private static string ColorStatus(PathTarget target,bool en)
        {
            var info=new AdvancedColorInfo2{Header=Header<AdvancedColorInfo2>(15,target)};
            int error=GetAdvancedColor2(ref info);
            if(error==0) return FormatAdvancedColor(info,en);
            var legacy=new AdvancedColorInfo{Header=Header<AdvancedColorInfo>(9,target)};
            int legacyError=GetAdvancedColor(ref legacy);
            return legacyError==0?FormatLegacyColor(legacy,en):"HDR / Advanced Color: "+Error(error,en);
        }
        internal static IEnumerable<string> Displays(bool en,CancellationToken cancellation)
        {
            var flags=ActivePaths|VirtualModeAware|VirtualRefreshAware;
            DisplayPath[] paths;ModeInfo[] modes;int error;
            if(!TryPaths(flags,out paths,out modes,out error) && (error==InvalidParameter || error==NotSupported))
            {
                flags=ActivePaths|VirtualModeAware;
                if(!TryPaths(flags,out paths,out modes,out error) && (error==InvalidParameter || error==NotSupported))
                {
                    flags=ActivePaths;
                    TryPaths(flags,out paths,out modes,out error);
                }
            }
            if(error!=0) throw new Win32Exception(error);
            bool aware=(flags&VirtualModeAware)!=0;
            int count=0;
            foreach(var path in paths.Where(p=>(p.Flags&PathActive)!=0))
            {
                cancellation.ThrowIfCancellationRequested();count++;
                var target=path.Target;
                var name=new TargetName{Header=Header<TargetName>(2,target)};
                int nameError=GetTargetName(ref name);
                string title=nameError==0&&!String.IsNullOrWhiteSpace(name.FriendlyName)?name.FriendlyName:
                    T(en,"Активный дисплей ","Active display ")+count.ToString(CultureInfo.CurrentCulture);
                if(target.TargetAvailable==0)
                {
                    yield return title+" • "+T(en,"Цель временно недоступна (топология меняется).","Target temporarily unavailable (topology change).");
                    continue;
                }
                var sourceMode=FindMode(modes,ModeIndex(path.Source.ModeIndex,path.Flags,aware),1,path.Source.Id,path.Source.Adapter);
                var targetMode=FindMode(modes,ModeIndex(target.ModeIndex,path.Flags,aware),2,target.Id,target.Adapter);
                string source=sourceMode.HasValue?Resolution(sourceMode.Value.Source.Width,sourceMode.Value.Source.Height,en):Unknown(en);
                string signal=targetMode.HasValue?Resolution(targetMode.Value.Target.ActiveSize.Width,targetMode.Value.Target.ActiveSize.Height,en):Unknown(en);
                var signalRate=targetMode.HasValue?targetMode.Value.Target.VSync.Hertz:null;
                var pathRate=target.RefreshRate.Hertz;
                string dynamic=(flags&VirtualRefreshAware)==0?Unknown(en):OnOff((path.Flags&PathBoostRefresh)!=0,en);
                yield return title+Environment.NewLine+T(en,"   Рабочий стол: ","   Desktop: ")+source+" • "+
                    T(en,"Сигнал дисплея: ","Display signal: ")+signal+Environment.NewLine+
                    T(en,"   Частота пути: ","   Path refresh rate: ")+Rate(target.RefreshRate,en)+
                    (signalRate.HasValue && (!pathRate.HasValue || Math.Abs(pathRate.Value-signalRate.Value)>0.01)?" • "+
                    T(en,"Вертикальная частота сигнала: ","Signal VSync frequency: ")+Rate(targetMode.Value.Target.VSync,en):"")+Environment.NewLine+
                    "   "+ColorStatus(target,en)+Environment.NewLine+T(en,"   Динамическая частота Windows (DRR): ","   Windows dynamic refresh rate (DRR): ")+dynamic;
            }
            if(count==0) yield return T(en,"Активных путей вывода рабочего стола не обнаружено.","No active desktop display paths returned.");
        }

        internal static string FormatPowerStatus(PowerStatus status,bool en)
        {
            string supply=status.ACLineStatus==1?T(en,"Сеть","AC"):status.ACLineStatus==0?T(en,"Без сетевого питания","AC offline"):Unknown(en);
            string battery=status.BatteryFlag==255?Unknown(en):(status.BatteryFlag&128)!=0?T(en,"Отсутствует","No battery"):
                (status.BatteryLifePercent<=100?status.BatteryLifePercent+" %":Unknown(en))+
                ((status.BatteryFlag&8)!=0?" • "+T(en,"Заряжается","Charging"):"");
            return T(en,"Питание: ","Power source: ")+supply+" • "+T(en,"Аккумулятор: ","Battery: ")+battery+" • "+
                T(en,"Экономия заряда: ","Battery saver: ")+(status.SystemStatusFlag<=1?OnOff(status.SystemStatusFlag==1,en):Unknown(en));
        }
        internal static IEnumerable<string> Power(bool en)
        {
            PowerStatus status;
            bool hasStatus=GetSystemPowerStatus(out status);
            yield return hasStatus?FormatPowerStatus(status,en):T(en,"Питание: ","Power source: ")+Error(Marshal.GetLastWin32Error(),en);
            IntPtr pointer;
            uint error=PowerGetActiveScheme(IntPtr.Zero,out pointer);
            Guid scheme;
            try
            {
                if(error!=0) throw new Win32Exception((int)error);
                if(pointer==IntPtr.Zero) throw new InvalidOperationException("No active power scheme returned.");
                scheme=(Guid)Marshal.PtrToStructure(pointer,typeof(Guid));
            }
            finally { if(pointer!=IntPtr.Zero) LocalFree(pointer); }
            uint size=0;
            PowerReadFriendlyName(IntPtr.Zero,ref scheme,IntPtr.Zero,IntPtr.Zero,null,ref size);
            string name=Unknown(en);
            if(size>=2 && size<=8192 && size%2==0)
            {
                var bytes=new byte[size];
                if(PowerReadFriendlyName(IntPtr.Zero,ref scheme,IntPtr.Zero,IntPtr.Zero,bytes,ref size)==0 && size<=bytes.Length && size%2==0)
                {
                    string friendly=Encoding.Unicode.GetString(bytes,0,(int)size).TrimEnd('\0');
                    if(!String.IsNullOrWhiteSpace(friendly)) name=friendly;
                }
            }
            yield return T(en,"Активная схема: ","Active power scheme: ")+name+" • "+scheme.ToString("D");
            // Configured maximum processor state is a policy value, never a measured thermal reading.
            var subgroup=new Guid("54533251-82be-4824-96c1-47b60b740d00");
            var setting=new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");
            uint ac,dc;
            bool hasAc=PowerReadACValueIndex(IntPtr.Zero,ref scheme,ref subgroup,ref setting,out ac)==0 && ac<=100;
            bool hasDc=PowerReadDCValueIndex(IntPtr.Zero,ref scheme,ref subgroup,ref setting,out dc)==0 && dc<=100;
            yield return T(en,"Настроенное максимальное состояние CPU (PROCTHROTTLEMAX, основной класс): ","Configured maximum CPU state (PROCTHROTTLEMAX, primary class): ")+
                T(en,"сеть ","AC ")+(hasAc?ac+" %":Unknown(en))+" • "+T(en,"батарея ","battery ")+(hasDc?dc+" %":Unknown(en));
            if(hasStatus && ((status.ACLineStatus==1 && hasAc && ac<100) || (status.ACLineStatus==0 && hasDc && dc<100)))
                yield return T(en,"В текущей схеме для используемого источника задан предел ниже 100 %. Это параметр политики питания.",
                    "This scheme configures a limit below 100% for the current power source. This is a power-policy setting.");
        }
    }

    public static partial class SystemEngine
    {
        internal static string ReadGamingDiagnostics(bool en,CancellationToken cancellation)
        {
            var r=new Report(en,cancellation,true);
            string time=DateTimeOffset.Now.ToString("T");
            r.Group(T(en,"Активные дисплеи и HDR","Active displays and HDR")+" • "+time+" • QueryDisplayConfig",()=>GamingDiagnostics.Displays(en,cancellation));
            r.Group(T(en,"Электропитание и настройка предела CPU","Power and configured CPU limit")+" • "+time+" • PowrProf / GetSystemPowerStatus",()=>GamingDiagnostics.Power(en));
            r.Rows(T(en,"Графические адаптеры и драйверы","Graphics adapters and drivers"),Cim,
                "SELECT Name,DriverVersion,DriverDate,ConfigManagerErrorCode FROM Win32_VideoController",x=>
                Line(x,"Name","DriverVersion")+" • "+T(en,"Код PnP: ","PnP code: ")+Value(x["ConfigManagerErrorCode"])+" • "+
                T(en,"Дата драйвера: ","Driver date: ")+GamingDriverDate(x["DriverDate"],en));
            r.Rows(T(en,"Процессор • текущая выборка","Processor • current sample"),Cim,
                "SELECT Name,PercentProcessorTime,ProcessorFrequency,PercentPerformanceLimit,PerformanceLimitFlags FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'",
                x=>T(en,"Время занятости: ","Busy time: ")+Value(x["PercentProcessorTime"])+" % • "+
                    ((x["ProcessorFrequency"]!=null && Convert.ToUInt32(x["ProcessorFrequency"])>0)?Value(x["ProcessorFrequency"])+" MHz":T(en,"Частота недоступна","Frequency unavailable"))+" • "+
                    T(en,"Предел производительности (счётчик Windows): ","Performance limit (Windows counter): ")+Value(x["PercentPerformanceLimit"])+" % • Flags: "+Value(x["PerformanceLimitFlags"]));
            r.Group(T(en,"GPU • наиболее загруженные экземпляры движков","GPU • busiest engine counter instances")+" • "+time+" • Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine",()=>GpuCounters(en,cancellation));
            r.Group(T(en,"Режимы графики и ограничения измерений","Graphics modes and measurement scope"),()=>new[]{
                T(en,"Hardware-accelerated GPU Scheduling (HAGS): недоступно через поддерживаемый интерфейс чтения Winluma.","Hardware-accelerated GPU Scheduling (HAGS): unavailable through Winluma's supported read APIs."),
                T(en,"VRR конкретного монитора: недоступно. DRR — отдельный режим Windows.","Per-monitor VRR: unavailable. DRR is a separate Windows mode."),
                T(en,"Параметры HAGS / VRR: ms-settings:display-advancedgraphics-default. HDR и частота: ms-settings:display.","HAGS / VRR settings: ms-settings:display-advancedgraphics-default. HDR and refresh rate: ms-settings:display."),
                T(en,"Причина ограничений CPU (включая температурный троттлинг) и FPS игры по одной выборке недоступны.","CPU limit cause (including thermal throttling) and game FPS are unavailable from a single sample.")});
            cancellation.ThrowIfCancellationRequested();return r.ToString();
        }
        private static string GamingDriverDate(object date,bool en)
        {
            if(date==null) return T(en,"Недоступно","Unavailable");
            try { return ManagementDateTimeConverter.ToDateTime(Convert.ToString(date,CultureInfo.InvariantCulture)).ToShortDateString(); }
            catch(ArgumentException) { return T(en,"Недоступно","Unavailable"); }
        }
        private static IEnumerable<string> GpuCounters(bool en,CancellationToken cancellation)
        {
            var counters=new List<KeyValuePair<string,double>>();
            foreach(var row in Query(Cim,"SELECT Name,UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
            {
                cancellation.ThrowIfCancellationRequested();
                if(row["UtilizationPercentage"]==null || row["Name"]==null) continue;
                double usage=Convert.ToDouble(row["UtilizationPercentage"],CultureInfo.InvariantCulture);
                if(usage>=0 && usage<=100) counters.Add(new KeyValuePair<string,double>(Value(row["Name"]),usage));
            }
            if(counters.Count==0) { yield return T(en,"Недоступно: провайдер не вернул пригодных счётчиков.","Unavailable: no usable counter values returned by the provider."); yield break; }
            var active=counters.Where(x=>x.Value>0).OrderByDescending(x=>x.Value).ToArray();
            yield return T(en,"Активные экземпляры: ","Active counter instances: ")+active.Length+" / "+counters.Count+
                T(en," • каждый счётчик относится к своему экземпляру движка."," • each counter measures its own engine instance.");
            foreach(var counter in active.Take(6)) yield return counter.Key+" • "+counter.Value.ToString("0.#",CultureInfo.CurrentCulture)+" %";
        }
    }
}
