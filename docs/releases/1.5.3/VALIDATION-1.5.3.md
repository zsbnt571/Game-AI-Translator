# Fusion 1.5.3 · Validation

- Windows x64. The desktop candidate passed 113 quick and 160 full checks. Layout checks covered ten interface languages. These are automated checks, not game compatibility percentages.
- The release packages retain the tested portable executable and application assemblies. The ZIP was started with an empty library and global input disabled, using the default local data directory. It displayed version 1.5.3 and exited normally.
- The ZIP and 7z payloads were independently extracted. All 8,767 member paths and SHA-256 digests match. The source archive contains 2,039 files. A fresh source extraction built the desktop program and three helper packages using cached dependencies. The developer build is not a bit-for-bit reproduction of the assembled portable package.
- The release files were checked for user data, private paths and nonempty service credentials. See [SHA256SUMS.txt](SHA256SUMS.txt) and the [per-file manifests](manifests).
- Steam testing included real launches and local translations. Playtime and achievements were not independently verified. Some adapters only support particular game versions or script formats. See [release notes](RELEASE-NOTES-1.5.3.md) and [known limitations](KNOWN-ISSUES.en.md).
