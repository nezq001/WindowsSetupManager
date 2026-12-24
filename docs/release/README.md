# Winluma releases

- [Current public downloads](https://github.com/nezq001/Winluma/releases/latest)
- [Transition to 1.2.0](../releases/1.2.0.md)
- [Previous 1.1.0 release](../releases/1.1.0.md)
- [Signing and validation](../RELEASE.md)
- [Acceptance evidence](../testing/TEST_RESULTS.md)

## Compatibility

Keep the original installer AppId, installation path, registry keys and data directories. WindowsSetupManager.exe, Wsm.DriverHost.exe and the versioned Wsm.Update helper keep their internal identifiers. Changing them would require a separate upgrade test. The interface, Start menu and new package names use Winluma.

The repository moved to [nezq001/Winluma](https://github.com/nezq001/Winluma) after 1.2.0 shipped. The 1.1.0 checker rejects HTTP redirects. The new client queries the numeric repository ID for discovery. Preserve published asset names, tag history and checksums. Historical release notes, lab logs, archived design reviews and earlier screenshots retain their original product names.
