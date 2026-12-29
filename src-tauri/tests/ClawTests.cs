// Standalone .NET Framework tests. No WMI, IGCL, driver, task or UAC required.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal sealed class FakeAcpi : IAcpi
{
    internal byte[] mode = new byte[32], flag = new byte[32], watts = new byte[32];
    internal byte[][] curves = { new byte[32], new byte[32] };
    internal List<string> writes = new List<string>();
    internal string fail, ignore;
    internal bool badSize, missingFans, zeroOnAuto, maskWattsOutsideManual;
    internal bool zeroWhileCustom;

    public FakeAcpi()
    {
        mode[3] = 0xc1;
        mode[5] = 0xd0;
        flag[1] = 0x05;
        flag[3] = 4;
        watts[1] = 17;
        watts[2] = 19;
        foreach (var t in curves) {
            new byte[] { 1, 58, 70, 74, 76, 78, 80, 84, 94 }.CopyTo(t, 0);
            t[31] = 0xec;
        }
    }

    public byte[] Call(string method, byte[] input)
    {
        if (input.Length != 32) throw new Exception("size");
        int sub = input[0];
        string key = method.Substring(4) + sub;
        byte[] register;
        switch (key) {
            case "AP0": register = mode; break;
            case "AP1": register = flag; break;
            case "SlaveBattery1": register = watts; break;
            case "Fan1": case "Fan2":
                if (missingFans) throw new IOException();
                register = curves[sub - 1]; break;
            default: throw new Exception(key);
        }
        byte[] response = new byte[badSize ? 31 : 32];
        if (method.StartsWith("Set_")) {
            writes.Add(key);
            if ((key == "Fan1" || key == "Fan2") && input[1] == 0 && (flag[1] & 128) != 0)
                zeroWhileCustom = true;
            if (fail == key) throw new IOException();
            if (ignore != key) {
                input.CopyTo(register, 0);
                if (key == "AP0" && zeroOnAuto && (input[3] & 15) != 6) {
                    watts[1] = 0;
                    watts[2] = 0;
                }
            }
        } else {
            if (input.Skip(1).Any(b => b != 0)) throw new Exception("non-zero request");
            Array.Copy(register, response, response.Length);
            if (key == "SlaveBattery1" && maskWattsOutsideManual && (mode[3] & 15) != 6) {
                response[1] = 0;
                response[2] = 0;
            }
        }
        response[0] = 1;
        return response;
    }
}

internal static class ClawTests
{
    static int checks;
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
        ++checks;
    }

    static void Reject(Action action)
    {
        try { action(); } catch (InvalidDataException) { ++checks; return; }
        throw new Exception("request accepted");
    }

    static void Power()
    {
        var fake = new FakeAcpi();
        var ec = new Firmware(fake);
        var original = ec.Snapshot(false);
        var manual = new[] { 6, 8, 10 };
        Check(!original.writable && original.power.SequenceEqual(new[] { 1, 17, 19 }), "read-only");
        Check(Firmware.Valid(false, new[] { 2, 35, 45 }), "endurance");
        foreach (var p in new[] { new[] { 0, 8, 10 }, new[] { 1, 7, 45 }, new[] { 2, 8, 46 },
                new[] { 6, 36, 45 }, new[] { 6, 35, 36 }, new[] { 6, 8 } })
            Reject(() => ec.Apply(false, original.power, p));
        Reject(() => ec.Apply(false, manual, original.power));
        Check(fake.writes.Count == 0, "validation before writes");
        var result = ec.Apply(false, original.power, manual);
        Check(result.error == null && result.power.SequenceEqual(manual), "watts");
        Check(fake.mode[3] == 0xc6 && fake.mode[5] == 0xd0 && fake.watts.Skip(3).All(b => b == 0), "AP masking");
        Check(fake.writes.SequenceEqual(new[] { "SlaveBattery1", "AP0" }), "manual gate last");
        ec.Apply(false, manual, manual);
        Check(fake.writes.Count == 2, "no redundant writes");
        Check(ec.Apply(false, manual, original.power).power.SequenceEqual(original.power), "restore");
        fake.ignore = "AP0";
        result = ec.Apply(false, original.power, manual);
        Check(result.error == "reverted" && original.power.SequenceEqual(result.power), "ack is not readback");
    }

    static void Fans()
    {
        var fake = new FakeAcpi();
        var ec = new Firmware(fake);
        var initial = ec.Snapshot(true).fans;
        var curve = (int[])initial.Clone();
        curve[0] = 1;
        curve[1] = 59;
        curve[14] = 87;
        foreach (var p in new[] { new[] { 1, 0 }, new[] { 1, 71 }, new[] { 7, 83 }, new[] { 14, 101 } }) {
            var bad = (int[])curve.Clone();
            bad[p[0]] = p[1];
            Reject(() => ec.Apply(true, initial, bad));
        }
        fake.fail = "Fan2";
        var partial = ec.Apply(true, initial, curve);
        Check(partial.error == "reverted" && partial.fans.SequenceEqual(initial), "rollback both tables");
        Check(fake.writes.SequenceEqual(new[] { "Fan1", "Fan2", "Fan1" }), "never enable partial profile");
        fake.fail = null;
        fake.writes.Clear();
        var result = ec.Apply(true, initial, curve);
        Check(result.fans.SequenceEqual(curve) && result.error == null, "curve");
        Check(fake.writes.SequenceEqual(new[] { "Fan1", "Fan2", "AP1" }), "fan gate last");
        Check(fake.flag[1] == 0x85 && fake.flag[3] == 4 && fake.curves.All(t => t[8] == 94 && t[31] == 0xec), "opaque fields");
        Check(ec.Apply(true, curve, initial).fans.SequenceEqual(initial) && fake.flag[1] == 5, "firmware restore");
        fake.missingFans = true;
        var state = ec.Snapshot(true);
        Check(state.fans == null && state.power != null, "partial capabilities");
        fake.badSize = true;
        Check(ec.Snapshot(true).power == null, "truncated package");
    }

    static void ObservedCg3em()
    {
        var fake = new FakeAcpi();
        fake.mode[3] = 0xc6;
        fake.watts[1] = 8;
        fake.watts[2] = 10;
        foreach (var t in fake.curves) new byte[] { 0, 60, 64, 68, 74, 80, 84 }.CopyTo(t, 1);
        var ec = new Firmware(fake);
        var state = ec.Snapshot(false);
        var auto = new[] { 0, 0, 60, 64, 68, 74, 80, 84, 0, 60, 64, 68, 74, 80, 84 };
        Check(state.power.SequenceEqual(new[] { 6, 8, 10 }) && state.fans.SequenceEqual(auto), "ClawRead v2 sample");
        Check(Firmware.Valid(true, auto) && !state.writable && fake.writes.Count == 0, "inactive idle zero");
        var custom = (int[])auto.Clone();
        custom[0] = 1;
        Reject(() => ec.Apply(true, auto, custom));
        custom[1] = 60;
        Reject(() => ec.Apply(true, auto, custom));
        custom[8] = 60;
        var bad = (int[])auto.Clone();
        bad[2] = 0;
        Reject(() => ec.Apply(true, auto, bad));
        Check(fake.writes.Count == 0, "no zero in a custom or non-idle slot");
        fake.fail = "Fan2";
        Check(ec.Apply(true, auto, custom).error == "reverted" && ec.Snapshot(false).fans.SequenceEqual(auto),
            "partial change restores idle zero while still in auto");
        fake.fail = null;
        fake.writes.Clear();
        Check(ec.Apply(true, auto, custom).fans.SequenceEqual(custom), "activate custom from user sample");
        Check(fake.writes.SequenceEqual(new[] { "Fan1", "Fan2", "AP1" }), "prepare both before activation");
        fake.writes.Clear();
        fake.ignore = "AP1";
        var refused = ec.Apply(true, custom, auto);
        Check(refused.error == "reverted" && refused.fans.SequenceEqual(custom), "auto flag refused");
        Check(fake.writes.SequenceEqual(new[] { "AP1" }), "no table write after refused flag");
        fake.ignore = null;
        fake.writes.Clear();
        Check(ec.Apply(true, custom, auto).fans.SequenceEqual(auto), "restore both captured tables");
        Check(fake.writes.SequenceEqual(new[] { "AP1", "Fan1", "Fan2" }) && !fake.zeroWhileCustom,
            "confirm firmware control before restoring zeros");

        // AI Engine / Endurance reporting dormant 0/0 W
        var aiZero = new FakeAcpi();
        aiZero.mode[3] = 0xc1;
        aiZero.watts[1] = 0;
        aiZero.watts[2] = 0;
        aiZero.zeroOnAuto = true;
        var ecZero = new Firmware(aiZero);
        var zeroRead = ecZero.Snapshot(true).power;
        Check(zeroRead.SequenceEqual(new[] { 1, 0, 0 }) && Firmware.Valid(false, zeroRead), "AI Engine 0/0 valid");
        Check(Firmware.Valid(false, new[] { 2, 0, 0 }) && !Firmware.Valid(false, new[] { 6, 0, 0 }), "0/0 rejected in Manual");
        Reject(() => ecZero.Apply(false, zeroRead, new[] { 6, 0, 0 }));
        Check(ecZero.Apply(false, zeroRead, new[] { 2, 0, 0 }).power.SequenceEqual(new[] { 2, 0, 0 }), "AI Engine 0/0 -> Endurance 0/0");
        Check(aiZero.writes.SequenceEqual(new[] { "AP0" }), "mode switch does not write 0/0 to SlaveBattery");
        aiZero.writes.Clear();
        var toManual = ecZero.Apply(false, new[] { 2, 0, 0 }, new[] { 6, 14, 16 });
        Check(toManual.error == null && toManual.power.SequenceEqual(new[] { 6, 14, 16 }), "0/0 -> Manual 14/16");
        Check(aiZero.writes.SequenceEqual(new[] { "SlaveBattery1", "AP0" }), "stage watts before Manual");
        aiZero.writes.Clear();
        var backToAi = ecZero.Apply(false, new[] { 6, 14, 16 }, new[] { 1, 14, 16 });
        Check(backToAi.error == null && backToAi.power.SequenceEqual(new[] { 1, 0, 0 }), "Manual -> AI Engine zeroed by firmware");
        Check(aiZero.writes.SequenceEqual(new[] { "AP0" }), "entering AI Engine writes only AP0");

        // Firmware that hides SlaveBattery reads as 0/0 while outside Manual
        var masked = new FakeAcpi();
        masked.mode[3] = 0xc1;
        masked.watts[1] = 0;
        masked.watts[2] = 0;
        masked.maskWattsOutsideManual = true;
        var ecMasked = new Firmware(masked);
        var maskedManual = ecMasked.Apply(false, new[] { 1, 0, 0 }, new[] { 6, 18, 20 });
        Check(maskedManual.error == null && maskedManual.power.SequenceEqual(new[] { 6, 18, 20 }), "masked 0/0 -> Manual");
        var maskedBack = ecMasked.Apply(false, new[] { 6, 18, 20 }, new[] { 1, 0, 0 });
        Check(maskedBack.error == null && maskedBack.power.SequenceEqual(new[] { 1, 0, 0 }), "masked Manual -> AI Engine restore");
        var maskedAuto = ecMasked.Apply(false, new[] { 1, 0, 0 }, new[] { 1, 14, 16 });
        Check(maskedAuto.error == null && maskedAuto.power.SequenceEqual(new[] { 1, 0, 0 }), "masked AI Engine profile stays 0/0");
        masked.ignore = "SlaveBattery1";
        masked.watts[1] = 0;
        masked.watts[2] = 0;
        var maskedFail = ecMasked.Apply(false, new[] { 1, 0, 0 }, new[] { 6, 18, 20 });
        Check(maskedFail.error == "reverted" && maskedFail.power.SequenceEqual(new[] { 1, 0, 0 }), "masked failure reverts to AI Engine");
    }

    static void ButtonAndIntel()
    {
        Check(Bridge.ButtonName(0x220058) == "quick" && Bridge.ButtonName(0x58) == "quick", "Quick Settings");
        Check(Bridge.ButtonName(0x220029) == "center" && Bridge.ButtonName(0x29) == "center", "MSI Center");
        foreach (uint other in new uint[] { 0, 0x22002a, 0x230058, 0x123429, uint.MaxValue })
            Check(Bridge.ButtonName(other) == null, "unrelated event");

        int current = 1, writes = 0, reads = 0;
        var result = new Intel.Result();
        Func<int?, int> access = next => {
            if (next.HasValue) { ++writes; current = next.Value; }
            else ++reads;
            return current;
        };
        Intel.Override(result, 0, null, null, access);
        Check(result.compatibility && result.mask == 15 && result.value == 1 && writes == 0 && reads == 1, "9261 GET only");
        Intel.Override(result, 0, 1, 1, access);
        Check(writes == 0 && reads == 2, "unchanged");
        foreach (int target in new[] { 2, 3, 0, 1 }) {
            int before = reads;
            Intel.Override(result, 0, current, target, access);
            Check(result.value == target && current == target && reads == before + 2, "verified override and restore");
        }
        Reject(() => Intel.Override(result, 0, 2, 3, access));
        Reject(() => Intel.Override(result, 0, null, 2, access));
        Reject(() => Intel.Override(result, 0, 1, 4, access));
        Reject(() => Intel.Override(result, 0, 1, 3, next => 1));
        Reject(() => Intel.Override(result, 0, 1, 3, next => { throw new InvalidDataException("missing profile"); }));
        Reject(() => Intel.Override(result, 0, null, null, next => -1));
        Reject(() => Intel.Override(result, 0, null, null, next => 4));
        Reject(() => Intel.Override(result, 16, null, null, access));
        Reject(() => Intel.Override(result, 14, null, null, access));
        Reject(() => Intel.Override(result, 5, null, null, access));
        Intel.Override(result, 3, null, null, access);
        Check(!result.compatibility && result.mask == 3, "preserve nonzero subset");
        Reject(() => Intel.Override(result, 3, 1, 2, access));
        Check(writes == 4 && current == 1, "no unexpected SET");
    }

    public static void Main()
    {
        const string maker = "Micro-Star International Co., Ltd.";
        const string ex = "Claw 8 EX AI+ CG3EM";
        Check(Bridge.Model(maker, ex, maker, "MS-1T91"), "CG3EM");
        Check(!Bridge.Model(maker, ex, maker, "MS-1T910"), "unknown board");
        Check(!Bridge.Model("Other", ex, maker, "MS-1T91"), "vendor");
        Check(!Bridge.Model(maker, "Claw 8 AI+ A2VM", maker, "MS-1T91"), "A2VM");
        Check(!Bridge.Model(maker, "Claw A1M", maker, "MS-1T91"), "A1M");
        Check(Bridge.IsWriter("XboxGamingBarHelper"), "ClawTweaks logon helper without QAM");
        Check(Bridge.IsWriter("xboxgamingbarhelper"), "case-insensitive helper name");
        Check(Bridge.IsWriter("ClawConfigurator.Helper"), "existing prefix guard");
        Check(!Bridge.IsWriter("GameBar") && !Bridge.IsWriter("GameBarFTServer")
            && !Bridge.IsWriter("XboxGameBarWidgets"), "Windows Game Bar alone is not a writer");
        Check(!Bridge.IsWriter("AsterClaw"), "do not block the Aster bridge itself");
        Power();
        Fans();
        ObservedCg3em();
        ButtonAndIntel();
        var peer = System.Threading.Tasks.Task.Run(() => Bridge.Exchange(line => line == "probe" ? "ok" : "bad"));
        Check(Bridge.Ask("probe") == "ok" && peer.Wait(3000), "same-user pipe handshake");
        var missing = Intel.Probe("", null, null, delegate(ref Intel.Init args, out IntPtr api) { throw new DllNotFoundException(); });
        Check(missing.mask == 0 && missing.error == "DllNotFoundException", "driver absent");
        var old = Intel.Probe("", null, null, delegate(ref Intel.Init args, out IntPtr api) { throw new EntryPointNotFoundException(); });
        Check(old.mask == 0 && old.error == "EntryPointNotFoundException", "old runtime");
        Check(Intel.ValidName("") && Intel.ValidName("Game-Win64.exe"), "global or basename");
        Check(!Intel.ValidName(@"C:\Game.exe") && !Intel.ValidName("../test.exe") && !Intel.ValidName("a.exe\n"), "invalid IGCL scope");
        Check(Intel.Allowed(5, 2) && !Intel.Allowed(5, 1) && !Intel.Allowed(5, 3), "partial mask");
        Check(!Intel.Allowed(0, 1) && !Intel.Allowed(15, 4), "missing capabilities");
        Console.WriteLine("Passed {0} checks", checks);
    }
}
