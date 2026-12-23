using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Wsm
{
    internal static class DriverBatch
    {
        internal const int Limit=20;
        internal static string BackupRoot {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"WindowsSetupManager.DriverBackups"); }
        }
        internal static bool Valid(string value) {
            if(String.IsNullOrEmpty(value)||value.Length>Limit*65) return false;
            var tickets=value.Split(',');
            return tickets.Length>=1 && tickets.Length<=Limit && tickets.Distinct(StringComparer.Ordinal).Count()==tickets.Length &&
                tickets.All(x=>Regex.IsMatch(x,@"\A[0-9a-f]{64}\z"));
        }
        internal static DriverCandidate[] Resolve(string value,DriverCandidate[] candidates) {
            if(!Valid(value)) throw new ArgumentException("Invalid batch.");
            var plan=value.Split(',').Select(key=>candidates.SingleOrDefault(c=>DriverTicket.Key(c)==key)).ToArray();
            if(plan.Any(c=>c==null) || plan.Select(c=>c.Instance).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Length)
                throw new InvalidOperationException("Selection expired or multiple drivers selected for one device.");
            return plan;
        }
        // Keep remaining devices untouched after failure, cancellation, reboot, or unverified binding.
        internal static int Execute(DriverCandidate[] plan,Func<DriverCandidate,int> apply) {
            foreach(var candidate in plan){
                int code=apply(candidate);
                if(code!=0) return code;
            }
            return 0;
        }

        // No device is changed until every original package is saved and verified.
        internal static int ExecuteWithBackup(DriverCandidate[] plan,Action<DriverCandidate> validate,
            Action<DriverCandidate[]> backup,Action<DriverCandidate> verify,Func<DriverCandidate,int> apply) {
            if(plan==null || plan.Length==0 || plan.Length>Limit || plan.Any(c=>c==null) ||
                plan.Select(c=>c.Instance).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Length)
                throw new ArgumentException("Invalid batch plan.");
            foreach(var candidate in plan) validate(candidate);
            backup(plan);
            foreach(var candidate in plan) verify(candidate);
            foreach(var candidate in plan) validate(candidate);
            return Execute(plan,candidate=>{
                validate(candidate);
                verify(candidate);
                return apply(candidate);
            });
        }
    }
}
