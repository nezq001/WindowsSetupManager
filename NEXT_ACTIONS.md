# Next actions

1. Alpha.26 is verified and published. Its x64 and ARM64 native maintenance, 20-iteration stress, Server matrix and published upgrade evidence are in TEST_RESULTS.md.
2. Alpha.27 signature acceptance passed x64 and ARM64. Check its remaining prerelease gate and download the artifacts for SHA-256 verification once published.
3. Alpha.28 original-volume and restore-parent hardening passed the local core suite. Verify packaging, hosted x64 and Windows 11 ARM64 native maintenance and the newly hash-pinned alpha.26 legacy upgrade before recording a verified release.
4. Publisher signing and physical driver binding across a Windows 11 x64 reboot require suitable isolated resources.
