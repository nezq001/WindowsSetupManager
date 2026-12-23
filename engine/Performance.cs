using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;

namespace Wsm
{
    public static partial class SystemEngine
    {
        private static string Capacity(object value)
        {
            uint capacity=Convert.ToUInt32(value,CultureInfo.InvariantCulture);
            return capacity==0 || capacity==uint.MaxValue ? "—" : capacity.ToString("N0")+" mWh";
        }

        private static void Performance(Report r)
        {
            bool en=r.En;
            r.Rows(T(en,"Время работы с момента загрузки","Uptime since boot"),Cim,
                "SELECT LastBootUpTime,LocalDateTime FROM Win32_OperatingSystem", x=>{
                    var boot=ManagementDateTimeConverter.ToDateTime((string)x["LastBootUpTime"]);
                    var sample=ManagementDateTimeConverter.ToDateTime((string)x["LocalDateTime"]);
                    return (sample-boot).ToString(@"d\.hh\:mm\:ss")+"   •   "+T(en,"Загрузка: ","Boot: ")+boot.ToString("g");
                });
            r.Rows(T(en,"Физическая и выделенная память","Physical and committed memory"),Cim,
                "SELECT AvailableBytes,CommittedBytes,CommitLimit FROM Win32_PerfFormattedData_PerfOS_Memory",x=>
                    T(en,"Доступно: ","Available: ")+GiB(x["AvailableBytes"])+"\n"+
                    T(en,"Выделено / предел: ","Committed / limit: ")+GiB(x["CommittedBytes"])+" / "+GiB(x["CommitLimit"]));
            r.Rows(T(en,"Аккумуляторы • заряд и ёмкость","Batteries • charge and capacity"),Cim,
                "SELECT Name,EstimatedChargeRemaining,DesignCapacity,FullChargeCapacity FROM Win32_Battery",x=>
                    Value(x["Name"])+"   •   "+Value(x["EstimatedChargeRemaining"])+" %\n"+
                    T(en,"Проектная ёмкость: ","Design capacity: ")+Capacity(x["DesignCapacity"])+"   •   "+
                    T(en,"Ёмкость полного заряда: ","Full charge capacity: ")+Capacity(x["FullChargeCapacity"]));
            r.Rows(T(en,"Циклы аккумулятора","Battery cycles"),@"root\wmi",
                "SELECT InstanceName,CycleCount FROM BatteryCycleCount",x=>Line(x,"InstanceName","CycleCount"));
        }

        private static string TestGateways(bool en)
        {
            var output=new List<string>();
            var addresses=new HashSet<IPAddress>();
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(nic.OperationalStatus!=OperationalStatus.Up || nic.NetworkInterfaceType==NetworkInterfaceType.Loopback) continue;
                foreach(var gateway in nic.GetIPProperties().GatewayAddresses)
                {
                    IPAddress address=gateway.Address;
                    if(address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || !addresses.Add(address)) continue;
                    var times=new List<long>();
                    int attempts=0;
                    string failure=null;
                    using(var ping=new Ping())
                        for(int i=0;i<4;i++)
                        {
                            try
                            {
                                attempts++;
                                var response=ping.Send(address,1000);
                                if(response.Status==IPStatus.Success) times.Add(response.RoundtripTime);
                                else failure=response.Status.ToString();
                            }
                            catch(PingException ex) { failure=Value(ex.GetBaseException().Message); break; }
                        }
                    string result=nic.Name+"   •   "+address+"\n"+T(en,"Ответы: ","Replies: ")+times.Count+"/"+attempts;
                    if(times.Count>0) result+="   •   RTT min/avg/max: "+times.Min()+"/"+times.Average().ToString("N1")+"/"+times.Max()+" ms";
                    if(failure!=null) result+="   •   "+failure;
                    output.Add(result);
                }
            }
            if(output.Count==0) output.Add(T(en,"У активных интерфейсов нет шлюза.","Active interfaces have no gateway."));
            return string.Join(Environment.NewLine+Environment.NewLine,output);
        }
    }
}
