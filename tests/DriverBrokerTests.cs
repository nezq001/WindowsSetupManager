using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Wsm;

internal static class DriverBrokerTests
{
    public static void Main()
    {
        string dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-cab-test-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            foreach(string name in new[]{"..\\outside","C:\\escape.inf","dir/escape","NUL.txt","nested\\part:stream","foo.\\file","x\\..\\y"})
            {
                bool rejected=false;
                try {Cabinet.Destination(dir,name);} catch(InvalidDataException){rejected=true;}
                if(!rejected) throw new Exception("Unsafe archive entry accepted: "+name);
            }
            string payload=Path.Combine(dir,"probe.txt"), cab=Path.Combine(dir,"probe.cab");
            File.WriteAllText(payload,"WSM cabinet fixture");
            using(var proc=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"makecab.exe"),
                "\""+payload+"\" \""+cab+"\""){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true}))
            {proc.WaitForExit();if(proc.ExitCode!=0)throw new IOException("makecab failed");}
            string target=Directory.CreateDirectory(Path.Combine(dir,"out")).FullName;
            Cabinet.Extract(cab,target);
            if(File.ReadAllText(Path.Combine(target,"probe.txt"))!="WSM cabinet fixture") throw new InvalidDataException("CAB readback mismatch");
            if(!DriverStage.ValidOffer("11111111-1111-1111-1111-111111111111.3") ||
                new[]{"bad","11111111-1111-1111-1111-111111111111.03","11111111-1111-1111-1111-111111111111.3 /install"}.Any(DriverStage.ValidOffer))
                throw new InvalidDataException("Offer parser");
            Console.WriteLine("PASS driver broker: Windows CAB roundtrip, entry boundaries, canonical update revision");
        } finally {Directory.Delete(dir,true);}
    }
}
