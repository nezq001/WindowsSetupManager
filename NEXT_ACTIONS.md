# Next actions

1. Alpha.26 is verified and published. Its x64 and ARM64 native maintenance, 20-iteration stress, Server matrix and published upgrade evidence are in TEST_RESULTS.md.
2. Alpha.27 signature acceptance passed x64 and ARM64. Both official prerelease assets were downloaded and verified against the manifest.
3. Alpha.28 is verified and published. Source-volume and restore-parent hardening passed x64, Windows 11 ARM64, Server 2022/2025, the eight-job upgrade matrix and 20 repeated suites.
4. Alpha.29 is published. Both official artifacts were verified after download, and repeated suites and Server compatibility passed.
5. Alpha.30 is published and both official hashes are verified. Full native acceptance, nine published journal upgrade tests, 20 repeated suites and installation/uninstallation of the exact published packages on Windows 11 ARM64 passed. Verify the separate in-place package upgrade from alpha.29 to alpha.30 and record the result.
6. Publisher signing and physical driver binding across a Windows 11 x64 reboot require suitable isolated resources.
