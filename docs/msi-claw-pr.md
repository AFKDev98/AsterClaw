# Draft PR – Add MSI Claw 8 EX controls to Aster Quick Settings

## Scope

Target the CG3EM / MS-1T91 running Aster 1.3.5. Let the player configure sustained and burst power, performance mode and the two fans in the Control Center. Support global changes, optional per-game EC profiles and explicit restore. Keep A1M, A2VM and unverified boards disabled. Existing ASUS, Lenovo, Windows power controls and Lossless Scaling retain their own paths.

Query Intel's installed IGCL runtime for XeSS frame generation support. Use a basename for per-application queries and no name for global settings. Enable selection only with a usable enum mask and a successful read of that scope. Never start a second frame generation system automatically.

## Implementation and attribution

- Rust handles SMBIOS detection, Tauri IPC, the recovery file, game transitions and power notifications. The Windows build uses the .NET Framework compiler to package a short-lived C# bridge. The existing authenticated installation and elevated setup task are reused. The task connects to a user-restricted local pipe. The bridge checks both peer images, device identity, allowed operations, ranges and expected readings.
- The EC protocol is adapted from [ClawConfigurator](https://github.com/Stev3FrencH/ClawConfigurator/tree/fdb2e3acfbafe94a584425f1185a616d0e329c42) by Stev3FrencH under MIT. The license ships in the Claw resource directory. Handheld Companion and ClawTweaks were comparison references only. The Intel runtime comes from the driver. No third-party driver, header, service or Game Bar widget is bundled.

## Results and outstanding risks

- Windows .NET Framework x64 compilation succeeded. The standalone suite passed 53 checks including the observed zero-idle automatic tables, a rejected switch to automatic, independent readback, rollback, absent driver entry points and same-user pipe communication. The pipe test did not cross an elevation boundary.
- Pure frontend helper checks ran in V8 with type annotations removed. Node, npm, Git, Cargo and rustfmt were unavailable. The full frontend build, Rust tests, formatting and installer are unverified. The source archive also lacks the configured CemuReady-2.6 packaging resource.
- On the target Arc B390, driver 32.0.101.9261 reported global FG enum 1 with a zero supported-types mask. Selection stays disabled. A per-application read of aster.exe returned DATA_NOT_FOUND. No IGCL writes were attempted.
- The owner's elevated ClawRead v2 diagnostic read all five 32-byte WMI responses successfully. The device reported manual 8/10 W and automatic control with both stored curves at `[0,60,64,68,74,80,84]`. No hardware writes, service installation, shell changes or live game tests were performed. A matching readback alone cannot demonstrate that the EC enforces a limit. Firmware changes, competing utilities, driver changes and interrupted writes remain risks. Validate fan speed, package power, temperatures, restore, Aster task elevation, wake, reboot and desktop recovery with the [manual checklist](msi-claw.md) before release.
