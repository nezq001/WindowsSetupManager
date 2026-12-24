# Next actions

The latest verified artifact set is [v0.1.0-alpha.30](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.30), source `35649d2c964924890b57cace6929285c765ca8dc`. Both downloaded binary SHA-256 values matched. Windows Server x64 and Windows 11 ARM64 native maintenance, Windows 11 installation and in-place package upgrade, nine published journal-upgrade jobs and 20 repeated regression suites passed. Links and exact checksums are in [TEST_RESULTS.md](TEST_RESULTS.md).

1. Use the published-package workflow with verified hashes for future Windows 11 installation and upgrade acceptance.
2. Physical driver binding, reboot and rollback still require a suitable isolated Windows 11 Home or Pro x64 system with compatible devices.
3. Publisher signing requires an authorized signing identity. Winquora remains the preliminary brand pending a final naming decision.
