# Known issues and limits

- Winquora is provisional due to potential trademark similarity with QUORA. Permanent external renaming is deferred.
- Preview binaries lack a trusted publisher certificate; stable automatic updates remain gated by a trusted signed manifest and publisher verification.
- No independent Windows 11 Home/Pro hardware laboratory has been provided. Full device binding, reboot and rollback verification remains open.
- Some vendors use interactive download gateways, and external driver offers require exact compatible signed INF verification.
- Policy, Windows edition and hardware capabilities can make configuration options unavailable.
- Service writes affect startup mode only; runtime starting or stopping remains in the native Services console. External SCM tools may race with Winquora, so conflicting state retains the journal and blocks rollback.
- Cleanup supports only old, ordinary current-user files from two local directories. Backups require space and are retained after restoration; incompressible files and unsupported metadata are skipped. Missing parent directories or changed ACLs block automatic recovery.
