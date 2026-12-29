// Optional console diagnostic. This entry point has no settings, pipe or write command.
using System;
using System.Management;
using System.Security.Principal;
using System.Web.Script.Serialization;

internal static class ClawRead
{
    static void Failure(string step, Exception e)
    {
        var wmi = e as ManagementException;
        int code = wmi == null ? e.HResult : (int)wmi.ErrorCode;
        Console.WriteLine("{0} -> {1} (0x{2:X8}) {3}", step,
            wmi == null ? e.GetType().Name : wmi.ErrorCode.ToString(), code, e.Message);
    }

    static bool Check(string step, Action probe)
    {
        try {
            probe();
            Console.WriteLine(step + " -> OK");
            return true;
        } catch (Exception e) {
            Failure(step, e);
            return false;
        }
    }

    // Keep method errors visible even when Snapshot returns a partial reading.
    sealed class ReadTrace : IAcpi
    {
        readonly Acpi bus;
        internal ReadTrace(Acpi bus) { this.bus = bus; }
        public byte[] Call(string method, byte[] packet)
        {
            if (method != "Get_AP" && method != "Get_Fan" && method != "Get_SlaveBattery")
                throw new InvalidOperationException("Read only");
            string step = method + "[" + packet[0] + "]";
            try {
                var reply = bus.Call(method, packet);
                Console.WriteLine("{0} -> bytes={1}, status={2}", step,
                    reply == null ? 0 : reply.Length, reply != null && reply.Length > 0 ? reply[0].ToString() : "?");
                return reply;
            } catch (Exception e) {
                Failure(step, e);
                throw;
            }
        }
    }

    static int Main()
    {
        using (var identity = WindowsIdentity.GetCurrent()) {
            var admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            Console.WriteLine("ClawRead v2 | Admin={0} | x64={1}", admin, Environment.Is64BitProcess);
        }
        if (!Bridge.Here()) {
            Console.Error.WriteLine("Only Claw 8 EX AI+ CG3EM / MS-1T91.");
            return 1;
        }
        var json = new JavaScriptSerializer();
        Console.WriteLine("IGCL global: " + json.Serialize(Intel.Run("", null, null)));
        var standard = new ManagementScope(@"\\.\root\cimv2");
        if (Check(@"root\cimv2", standard.Connect)) {
            Check("Class Win32_OperatingSystem", () => {
                using (var type = new ManagementClass(standard, new ManagementPath("Win32_OperatingSystem"), null)) type.Get();
            });
        }
        var scope = new ManagementScope(@"\\.\root\wmi");
        if (!Check(@"root\wmi", scope.Connect)) return 2;
        foreach (var name in new[] { "MSI_ACPI", "Package_32" }) {
            Check("Class " + name, () => {
                using (var type = new ManagementClass(scope, new ManagementPath(name), null)) type.Get();
            });
        }
        string stage = "SELECT * FROM MSI_ACPI";
        try {
            using (var bus = new Acpi()) {
                Console.WriteLine(stage + " -> OK");
                stage = "Snapshot";
                var state = new Firmware(new ReadTrace(bus)).Snapshot(false);
                Console.WriteLine("MSI_ACPI: " + json.Serialize(state));
                return state.error == null ? 0 : 2;
            }
        } catch (Exception e) {
            Failure(stage, e);
            return 2;
        }
    }
}
