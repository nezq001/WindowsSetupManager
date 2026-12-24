# Next actions

1. Alpha.26 is verified and published. Its x64 and ARM64 native maintenance, 20-iteration stress, Server matrix and published upgrade evidence are in TEST_RESULTS.md.
2. Alpha.27 signature acceptance passed x64 and ARM64. Both official prerelease assets were downloaded and verified against the manifest.
3. Alpha.28 original-volume and restore-parent hardening passed the local suite and the eight-job legacy upgrade. Monitor the corrected x64 publication gate, ARM64 native coverage, Server matrix and stress runs.
4. Alpha.29 restore cancellation and phase display are integrated. Verify the versioned local package and native standard-user cancellation checks. Keep the current release source at the default-branch head through automated publication when workflow history differs.
5. Publisher signing and physical driver binding across a Windows 11 x64 reboot require suitable isolated resources.
