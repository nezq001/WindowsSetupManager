using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Wsm
{
    internal static class DriverTicket
    {
        public static bool CanStageClass(string name)
        {
            return String.Equals(name,"Monitor",StringComparison.OrdinalIgnoreCase)
                || String.Equals(name,"Media",StringComparison.OrdinalIgnoreCase)
                || String.Equals(name,"Camera",StringComparison.OrdinalIgnoreCase)
                || String.Equals(name,"Image",StringComparison.OrdinalIgnoreCase);
        }

        // A digest identifies the exact preview; it grants no authority.
        public static string Key(DriverCandidate c)
        {
            using(var stream=new MemoryStream())
            using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
            using(var sha=SHA256.Create())
            {
                foreach(string field in new[]{ "WSM-driver-v1",c.Instance,c.ClassGuid,c.CurrentInf,c.CurrentSection,
                    c.CurrentVersion,c.CurrentProvider,c.CurrentHash,c.Inf,c.Section,c.Version,c.Provider,c.Hash,c.Signer })
                    writer.Write(field??"");
                writer.Write(c.Rank);
                writer.Flush();
                return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
    }
}
