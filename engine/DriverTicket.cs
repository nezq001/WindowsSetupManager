using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Wsm
{
    internal static class DriverTicket
    {
        private static readonly string[] Classes = {"Monitor","Media","Image","Camera","Display","Net","System"};
        private static readonly string[] Guids = {
            "4d36e96e-e325-11ce-bfc1-08002be10318","4d36e96c-e325-11ce-bfc1-08002be10318",
            "6bdd1fc6-810f-11d0-bec7-08002be2092f","ca3e7ab9-b4c3-4ae6-8251-579ef933890f",
            "4d36e968-e325-11ce-bfc1-08002be10318","4d36e972-e325-11ce-bfc1-08002be10318",
            "4d36e97d-e325-11ce-bfc1-08002be10318"};
        public static string ClassName(string guid) {
            int index=Array.FindIndex(Guids,x=>String.Equals(x,guid,StringComparison.OrdinalIgnoreCase));
            return index<0?"":Classes[index];
        }
        public static bool CanStageClass(string name) {
            return Array.Exists(Classes,x=>String.Equals(x,name,StringComparison.OrdinalIgnoreCase));
        }
        internal static string ClassId(string name) {
            int index=Array.FindIndex(Classes,x=>String.Equals(x,name,StringComparison.OrdinalIgnoreCase));
            return index<0?null:Guids[index];
        }
        internal static bool IsChipset(string instance,string[] compatibleIds) {
            return instance.StartsWith("PCI\\",StringComparison.OrdinalIgnoreCase) && Array.Exists(compatibleIds,
                x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"\APCI\\CC_(?:0C05|0780)(?:[0-9A-F]{2})?\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        }
        // NetKVM on the two VirtIO adapters in VM run 51644149139. Published
        // OEM names and PCI location are assigned by Windows, so do not pin them.
        internal static bool ValidatedBinding(DriverCandidate c) {
            return ValidatedBinding(c,Environment.OSVersion.Version.Build);
        }
        internal static bool ValidatedBinding(DriverCandidate c,int build) {
            const string model=@"PCI\VEN_1AF4&DEV_1041&SUBSYS_11001AF4&REV_01\";
            return build==26100 && c!=null && ClassName(c.ClassGuid)=="Net" &&
                c.Instance!=null && c.Instance.Length>model.Length && c.Instance.StartsWith(model,StringComparison.OrdinalIgnoreCase) &&
                c.ProblemCode==0 && c.CurrentProvider=="Red Hat, Inc." && c.Provider==c.CurrentProvider &&
                c.CurrentSection=="kvmnet6.ndi" && c.Section==c.CurrentSection &&
                c.CurrentVersion=="100.101.104.28500" && c.Version=="100.103.104.30200" &&
                c.CurrentHash=="1F3D96F255FD38EFD0EC6C0474F1D14A82D3DED8A326D5D2383E97E26CCFC3E7" &&
                c.Hash=="60F7C0FF6815B6EDC7A8ACF2B46B83C4605DDFBACBCD74B15C9D9653159A3A45";
        }
        internal static void RequireValidatedBinding(DriverCandidate c) {
            if(!ValidatedBinding(c))
                throw new InvalidOperationException("Установка не проверена для этой конфигурации. / Installation is unverified for this configuration.");
        }

        internal static bool HighRisk(string guid) {
            string name=ClassName(guid); return name=="Display" || name=="Net" || name=="System";
        }
        internal static string Risk(string guid,bool en) {
            switch(ClassName(guid)) {
                case "Display": return en?"Display may go black; save work and have local recovery access.":"Экран может погаснуть. Сохраните работу и обеспечьте локальный доступ к восстановлению.";
                case "Net": return en?"Network may disconnect; use a local session and have the original driver available.":"Сеть может отключиться. Используйте локальный сеанс и сохраните исходный драйвер.";
                case "System": return en?"Chipset device can affect system stability. Have recovery access and a backup.":"Устройство чипсета может повлиять на стабильность системы. Подготовьте резервную копию и доступ к восстановлению.";
                default:return en?"Device may temporarily disconnect.":"Устройство может временно отключиться.";
            }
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

        // Independent of the proposed target, this identifies the original active driver.
        internal static string OriginalKey(DriverCandidate c) {
            using(var stream=new MemoryStream())
            using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
            using(var sha=SHA256.Create()) {
                foreach(string field in new[]{"WSM-original-v1",c.Instance,c.ClassGuid,c.CurrentInf,c.CurrentSection,
                    c.CurrentVersion,c.CurrentProvider,c.CurrentHash})writer.Write((field??"").ToUpperInvariant());
                writer.Flush();
                return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }
    }
}
