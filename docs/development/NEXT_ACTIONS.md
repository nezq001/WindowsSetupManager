# Winluma release checklist

1. Repeat [Windows 11 acceptance](../testing/WINDOWS_11_RELEASES.md) for the final release binaries with standard-user UAC. Keep the legacy storage and installation identifiers.
2. Leave the previous repository name unused to preserve redirects. Run the [published client check](https://github.com/nezq001/Winluma/actions/workflows/release-discovery.yml) to verify GitHub release discovery from Winluma 1.2.0.
3. Test both package formats and review the [release notes](../releases/1.2.0.md). Check [known limits](../user/KNOWN_ISSUES.md). Follow the [signing procedure](../RELEASE.md) for signed packages. Never distribute lab certificates or test builds.
4. Add results to the [test record](../testing/TEST_RESULTS.md). Continue the [hardware matrix](../../tests/driver-lab.md) with supported OEM devices.
