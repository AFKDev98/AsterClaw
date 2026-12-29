// CG3EM only. Protocol adapted from Stev3FrencH/ClawConfigurator (MIT).
// See resources/ClawConfigurator-LICENSE.txt and docs/msi-claw.md.
using System;
using System.IO;
using System.Linq;
using System.Management;

internal interface IAcpi
{
    byte[] Call(string method, byte[] packet);
}

internal sealed class Acpi : IAcpi, IDisposable
{
    readonly ManagementScope scope = new ManagementScope(@"\\.\root\wmi");
    readonly ManagementObject device;

    internal Acpi()
    {
        using (var query = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSI_ACPI")))
        using (var rows = query.Get()) {
            device = rows.Cast<ManagementObject>().Single();
        }
    }

    public void Dispose() { device.Dispose(); }

    public byte[] Call(string method, byte[] packet)
    {
        using (var args = device.GetMethodParameters(method))
        using (var type = new ManagementClass(scope, new ManagementPath("Package_32"), null))
        using (var data = type.CreateInstance()) {
            data["Bytes"] = packet;
            args["Data"] = data;
            using (var reply = device.InvokeMethod(method, args, null))
            using (var output = (ManagementBaseObject)reply["Data"])
                return (byte[])output["Bytes"];
        }
    }
}

internal sealed class Firmware
{
    readonly IAcpi bus;
    internal Firmware(IAcpi bus) { this.bus = bus; }

    internal sealed class State {
        // [performance mode, PL1, PL2] and [custom, seven duties for each fan].
        public int[] power, fans;
        public bool writable;
        public string error;
    }

    static byte[] Packet(int function)
    {
        var b = new byte[32];
        b[0] = (byte)function;
        return b;
    }

    byte[] Call(string method, byte[] input)
    {
        var reply = bus.Call(method, input);
        if (reply == null || reply.Length != 32 || reply[0] != 1) throw new InvalidDataException("packet");
        return reply;
    }

    static bool ValidPowerWatts(int[] values)
    {
        return values.Length == 3 && values[1] >= 8 && values[1] <= 35 && values[2] >= values[1] + 2 && values[2] <= 45;
    }

    static bool DormantZeroPower(int[] values)
    {
        return values.Length == 3 && (values[0] == 1 || values[0] == 2) && values[1] == 0 && values[2] == 0;
    }

    static bool Matches(bool fans, int[] actual, int[] target)
    {
        if (actual == null || !Valid(fans, actual)) return false;
        if (!fans && target[0] != 6 && (DormantZeroPower(actual) || DormantZeroPower(target)))
            return actual[0] == target[0];
        return actual.SequenceEqual(target);
    }

    internal static bool Valid(bool fans, int[] values)
    {
        if (values == null) return false;
        if (!fans) return values.Length == 3 && (values[0] == 1 || values[0] == 2 || values[0] == 6)
            && (ValidPowerWatts(values) || DormantZeroPower(values));
        if (values.Length != 15 || (values[0] != 0 && values[0] != 1)) return false;
        for (int i = 1; i <= 14; i++) {
            // CG3EM can report 0 at idle in its inactive tables. Never enable that in Custom.
            bool idle = i == 1 || i == 8;
            int minimum = idle && values[0] == 0 ? 0 : 1;
            if (values[i] < minimum || values[i] > 100 || (!idle && values[i] < values[i - 1])) return false;
        }
        // Aster policy, not an EC limit. Keep the two hottest bands at least
        // as high as MSI Auto on each fan, even when the lower points are edited.
        return values[0] == 0 || (values[6] >= 80 && values[7] >= 84 && values[13] >= 80 && values[14] >= 84);
    }

    int[] Read(bool fans)
    {
        if (!fans) {
            var ap = Call("Get_AP", Packet(0));
            var watts = Call("Get_SlaveBattery", Packet(1));
            return new int[] { ap[3] & 15, watts[1], watts[2] };
        }
        var result = new int[15];
        result[0] = Call("Get_AP", Packet(1))[1] >> 7;
        for (int i = 0; i < 2; ++i) {
            var table = Call("Get_Fan", Packet(i + 1));
            for (int j = 0; j < 7; ++j) result[1 + 7 * i + j] = table[j + 1];
        }
        return result;
    }

    internal State Snapshot(bool writable)
    {
        var state = new State { writable = writable };
        try { state.power = Read(false); } catch (Exception e) { state.error = e.GetType().Name; }
        try { state.fans = Read(true); } catch (Exception e) { state.error = e.GetType().Name; }
        return state;
    }

    // One register at a time. Never use Set_*'s acknowledgement as the actual value.
    void Set(bool fans, int part, int[] values)
    {
        if (part == 0) {
            var p = Call("Get_AP", Packet(fans ? 1 : 0));
            p[0] = (byte)(fans ? 1 : 0);
            if (fans) p[1] = (byte)((p[1] & 127) | (values[0] << 7));
            else p[3] = (byte)((p[3] & 240) | values[0]);
            Call("Set_AP", p);
        } else if (fans) {
            int start = 1 + (part - 1) * 7;
            var table = Call("Get_Fan", Packet(part));
            if (values[start] == 0 && (Call("Get_AP", Packet(1))[1] & 0x80) != 0)
                throw new InvalidDataException("custom");
            table[0] = (byte)part;
            for (int i = 0; i < 7; ++i) table[i + 1] = (byte)values[start + i];
            Call("Set_Fan", table);
        } else {
            if (!ValidPowerWatts(values)) throw new InvalidDataException("invalid");
            var watts = Packet(1);
            watts[1] = (byte)values[1];
            watts[2] = (byte)values[2];
            Call("Set_SlaveBattery", watts);
        }
    }

    void Commit(bool fans, int[] before, int[] target, int[] pending)
    {
        // Stage both tables before the custom flag. Stage watts before entering manual
        // so an old high pair never takes effect. Leave manual before restoring dormant watts.
        // Clear and verify the custom flag before restoring an inactive zero-idle table.
        int[] order = fans
            ? (target[0] == 0 ? new[] { 0, 1, 2 } : new[] { 1, 2, 0 })
            : (target[0] == 6 ? new[] { 1, 0 } : new[] { 0, 1 });
        foreach (int part in order) {
            int offset = part == 0 ? 0 : fans ? 1 + (part - 1) * 7 : 1;
            int count = part == 0 ? 1 : fans ? 7 : 2;
            if (!fans && part == 1 && DormantZeroPower(target)) continue;
            if (before.Skip(offset).Take(count).SequenceEqual(target.Skip(offset).Take(count))) continue;
            if (!Read(fans).SequenceEqual(pending)) throw new InvalidDataException("stale");
            Array.Copy(target, offset, pending, offset, count);
            Set(fans, part, target);
            var after = Read(fans);
            if (!fans && target[0] != 6 && after.Length == 3 && after[0] == target[0] && DormantZeroPower(after)) {
                Array.Copy(after, pending, 3);
                break;
            }
            if (!fans && part == 1 && target[0] == 6 && DormantZeroPower(before) && after.SequenceEqual(before)) {
                // Firmware hides or defers SlaveBattery reads while in AI Engine / Endurance.
                Array.Copy(before, pending, 3);
                Set(false, 0, target);
                var manual = Read(false);
                if (manual.Length != 3 || manual[0] != 6) throw new InvalidDataException("readback");
                Array.Copy(manual, pending, 3);
                if (!manual.SequenceEqual(target)) {
                    Set(false, 1, target);
                    after = Read(false);
                    if (!after.SequenceEqual(target)) throw new InvalidDataException("readback");
                    Array.Copy(after, pending, 3);
                }
                break;
            }
            if (!after.SequenceEqual(pending)) throw new InvalidDataException("readback");
        }
    }

    internal State Apply(bool fans, int[] expected, int[] target)
    {
        if (!Valid(fans, target) || !Valid(fans, expected)) throw new InvalidDataException("invalid");
        var before = Read(fans);
        if (!before.SequenceEqual(expected)) throw new InvalidDataException("stale");
        var pending = (int[])before.Clone();
        string error = null;
        try {
            Commit(fans, before, target, pending);
        } catch (Exception) {
            error = "partial";
            try {
                var now = Read(fans);
                // Only reverse steps still identifiable as ours, including a failed last Set.
                bool ours = now.Select((v, i) => v == before[i] || v == pending[i]).All(v => v);
                bool unappliedManual = !fans && before[0] != 6 && now.Length == 3 && now[0] == 6 && now[1] == 0 && now[2] == 0;
                if (ours && (Valid(fans, now) || unappliedManual)) {
                    Commit(fans, now, before, (int[])now.Clone());
                    if (Matches(fans, Read(fans), before)) error = "reverted";
                }
            } catch (Exception) { /* Report the partial state below. */ }
        }
        var state = Snapshot(true);
        var actual = fans ? state.fans : state.power;
        if (error != null) state.error = error;
        else if (!Matches(fans, actual, target)) state.error = "readback";
        return state;
    }
}
