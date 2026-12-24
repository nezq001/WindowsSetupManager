# Winluma release checklist

1. Test a clean install and in-place upgrade from the [published 1.1.0 packages](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.1.0) in separate Windows 11 x64 guests. Verify the stored language, profiles, backups, uninstall entry and shortcuts after repeating Setup.
2. Keep the repository address stable until clients can discover the transition release. Confirm the numeric API returns the expected repository and published metadata before any rename.
3. Test both package formats and review the [release notes](../releases/1.2.0.md). Check [known limits](../user/KNOWN_ISSUES.md). Follow the [signing procedure](../RELEASE.md) for signed packages. Never distribute lab certificates or test builds.
4. Add results to the [test record](../testing/TEST_RESULTS.md). Continue the [hardware matrix](../../tests/driver-lab.md) with supported OEM devices.
