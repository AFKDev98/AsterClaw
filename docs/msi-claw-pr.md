# Draft PR – Add MSI Claw 8 EX controls to Aster Quick Settings

## Scope

Target the CG3EM / MS-1T91 running Aster 1.3.6. Let the player configure sustained and burst power, performance mode and the two fans in the Control Center. Support global changes, optional per-game EC profiles and explicit restore. Keep A1M, A2VM and unverified boards disabled. Existing ASUS, Lenovo, Windows power controls and Lossless Scaling retain their own paths.

Query Intel's installed IGCL runtime for XeSS frame generation support. Use a basename for per-application queries and no name for global settings. Require feature 17, the enum type and a successful read of that scope. Respect advertised subsets. With an empty mask and a known current value, offer Intel's four enum values as compatibility options and verify each explicit change in the same scope. Never start a second frame generation system automatically.

## Implementation and attribution

- Rust handles SMBIOS detection, Tauri IPC, the recovery file, game transitions and power notifications. The Windows build uses the .NET Framework compiler to package a C# bridge. The existing authenticated installation and elevated setup task are reused. The task connects to a user-restricted local pipe. The bridge checks both peer images, device identity, allowed operations, ranges and expected readings.
- The dedicated Claw key sends a native panel request without Explorer or Game Bar. A temporary WMI subscription observes only the two MSI button codes. If access is denied, the authenticated task can start a read-only event relay. Quick Settings opens the panel by default. The other button toggles Aster’s per-process software pointer, with right-stick movement, left-stick scroll, bumper clicks and matching hints. A different panel binding, disabling the mouse or losing the listener clears the Claw override. No firmware mode switch or input filter is installed. Test the mapping, the alternate MSI Center M key, off, focus and resume on the actual CG3EM.
- The EC protocol is adapted from [ClawConfigurator](https://github.com/Stev3FrencH/ClawConfigurator/tree/fdb2e3acfbafe94a584425f1185a616d0e329c42) by Stev3FrencH under MIT. The license ships in the Claw resource directory. Handheld Companion and ClawTweaks were comparison references only. The Intel runtime comes from the driver. No third-party driver, header, service or Game Bar widget is bundled.

## Results and outstanding risks

- Windows .NET Framework x64 compilation succeeded. The standalone suite covers cases including the observed zero-idle automatic tables, a rejected switch to automatic, independent readback, rollback, absent driver entry points and same-user pipe communication. The pipe test did not cross an elevation boundary.
- The Windows workflow builds the frontend, runs the standalone C# tests, UI checks and handheld Rust tests, then packages an installer with standard Cemu support. The external CemuReady-2.6 resource is unavailable. See the run for each commit for results.
- On the target Arc B390, driver 32.0.101.9261 reported global FG enum 1 with a zero supported-types mask. The earlier build disabled selection. The new compatibility path still requires hardware validation. A per-application read of aster.exe returned DATA_NOT_FOUND. No IGCL writes were attempted.
- The owner's elevated ClawRead v2 diagnostic read all five 32-byte WMI responses successfully. The device reported manual 8/10 W and automatic control with both stored curves at `[0,60,64,68,74,80,84]`. No hardware writes, service installation, shell changes or live game tests were performed. A matching readback alone cannot demonstrate that the EC enforces a limit. Firmware changes, competing utilities, driver changes and interrupted writes remain risks. Validate fan speed, package power, temperatures, restore, Aster task elevation, wake, reboot and desktop recovery with the [manual checklist](msi-claw.md) before release.
