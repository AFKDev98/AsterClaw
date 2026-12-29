// IGCL v1.1, x64 Windows ABI. Only the driver's System32 copy may be loaded.
// Layouts and calls documented at https://intel.github.io/drivers.gpu.control-library/Control/api.html
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

internal static class Intel
{
    const int Generation = 17, EnumType = 4;
    const string Library = "ControlLib.dll";

    [StructLayout(LayoutKind.Explicit, Size = 36)]
    internal struct Init {
        [FieldOffset(0)] public int size;
        [FieldOffset(8)] public int version;
        [FieldOffset(16)] public int supported;
    }
    [StructLayout(LayoutKind.Explicit, Size = 320)]
    struct Adapter {
        [FieldOffset(0)] public int size;
        [FieldOffset(8)] public IntPtr luid;
        [FieldOffset(16)] public int length;
        [FieldOffset(20)] public int type;
        [FieldOffset(32)] public ulong driver;
        [FieldOffset(64)] public int vendor;
    }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Caps {
        [FieldOffset(0)] public int size;
        [FieldOffset(8)] public int count;
        [FieldOffset(16)] public IntPtr details;
    }
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    struct Detail {
        [FieldOffset(0)] public int feature;
        [FieldOffset(4)] public int type;
        [FieldOffset(8)] public ulong mask;
        [FieldOffset(16)] public uint defaultValue;
        [FieldOffset(48)] public byte perApp;
        [FieldOffset(64)] public short misc;
    }
    [StructLayout(LayoutKind.Explicit, Size = 56)]
    struct Setting {
        [FieldOffset(0)] public int size;
        [FieldOffset(8)] public int feature;
        [FieldOffset(16)] public IntPtr app;
        [FieldOffset(24)] public byte length;
        [FieldOffset(25)] public byte set;
        [FieldOffset(28)] public int type;
        [FieldOffset(32)] public int value;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Library)]
    static extern int ctlInit(ref Init args, out IntPtr api);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Library)]
    static extern int ctlClose(IntPtr api);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Library)]
    static extern int ctlEnumerateDevices(IntPtr api, ref int count, [Out] IntPtr[] devices);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Library)]
    static extern int ctlGetDeviceProperties(IntPtr device, ref Adapter properties);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Library)]
    static extern int ctlGetSupported3DCapabilities(IntPtr device, ref Caps caps);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Library)]
    static extern int ctlGetSet3DFeature(IntPtr device, ref Setting setting);

    internal sealed class Result {
        public string driver, error;
        public int mask, value;
        public bool perApp, live, compatibility;
    }

    static void Check(int code, string call)
    {
        if (code != 0) throw new InvalidDataException(call + " 0x" + code.ToString("X8"));
    }

    static Detail Features(IntPtr device)
    {
        var caps = new Caps { size = Marshal.SizeOf(typeof(Caps)) };
        Check(ctlGetSupported3DCapabilities(device, ref caps), "caps");
        int count = caps.count, stride = Marshal.SizeOf(typeof(Detail));
        if (count < 1 || count > 256) throw new InvalidDataException("count");
        var memory = Marshal.AllocHGlobal(stride * count);
        try {
            Marshal.Copy(new byte[stride * count], 0, memory, stride * count);
            caps.details = memory;
            Check(ctlGetSupported3DCapabilities(device, ref caps), "details");
            if (caps.count > count) throw new InvalidDataException("count");
            for (int i = 0; i < caps.count; ++i) {
                var item = (Detail)Marshal.PtrToStructure(memory + stride * i, typeof(Detail));
                if (item.feature == Generation) return item;
            }
            throw new InvalidDataException("feature");
        } finally { Marshal.FreeHGlobal(memory); }
    }

    static int Access(IntPtr device, string name, int? change)
    {
        var setting = new Setting {
            size = Marshal.SizeOf(typeof(Setting)), feature = Generation, type = EnumType,
            length = (byte)name.Length, set = (byte)(change.HasValue ? 1 : 0), value = change ?? 0,
            app = name.Length == 0 ? IntPtr.Zero : Marshal.StringToHGlobalAnsi(name)
        };
        var memory = setting.app;
        try {
            Check(ctlGetSet3DFeature(device, ref setting), change.HasValue ? "set" : "get");
            if (setting.type != EnumType) throw new InvalidDataException("type");
            return setting.value;
        } finally { Marshal.FreeHGlobal(memory); }
    }

    internal static bool ValidName(string name)
    {
        return name != null && (name == "" || (name.Length <= 127 &&
            Regex.IsMatch(name, @"\A[A-Za-z0-9_][A-Za-z0-9 ._()+-]*\.[eE][xX][eE]\z")));
    }

    internal static bool Allowed(int mask, int value)
    {
        return value >= 0 && value <= 3 && (mask & (1 << value)) != 0;
    }

    // Feature 17 on the CG3EM can have an empty SupportedTypes even when
    // GET succeeds. Intel's 3D sample sets the enum directly and checks GET.
    // These are candidate overrides, not a claim that the game supports MFG.
    internal static void Override(Result result, ulong reported, int? expected, int? change, Func<int?, int> access)
    {
        int initial = access(null);
        result.value = initial;
        if (initial < 0 || initial > 3) throw new InvalidDataException("mask");
        result.compatibility = reported == 0;
        int choices = result.compatibility ? 15 : (int)(reported & 15);
        if (!Allowed(choices, 0) || !Allowed(choices, initial) || choices == 1)
            throw new InvalidDataException("mask");
        result.mask = choices;
        if (!change.HasValue) return;
        if (expected != initial || !Allowed(choices, change.Value))
            throw new InvalidDataException("stale");
        if (change.Value == initial) return;
        access(change);
        result.value = access(null);
        if (result.value != change.Value) throw new InvalidDataException("readback");
    }

    internal static Result Run(string name, int? expected, int? change)
    {
        return Probe(name, expected, change, ctlInit);
    }

    internal delegate int Initialize(ref Init args, out IntPtr api);
    internal static Result Probe(string name, int? expected, int? change, Initialize initialize)
    {
        var result = new Result();
        try {
            if (!ValidName(name)) throw new InvalidDataException("name");
            var init = new Init { size = Marshal.SizeOf(typeof(Init)), version = 0x10001 };
            IntPtr api;
            Check(initialize(ref init, out api), "init");
            try {
                int count = 0;
                Check(ctlEnumerateDevices(api, ref count, null), "devices");
                if (count < 1 || count > 64) throw new InvalidDataException("devices");
                var devices = new IntPtr[count];
                Check(ctlEnumerateDevices(api, ref count, devices), "adapters");
                IntPtr device = IntPtr.Zero;
                foreach (var candidate in devices) {
                    var p = new Adapter { size = Marshal.SizeOf(typeof(Adapter)), luid = Marshal.AllocHGlobal(8), length = 8 };
                    var memory = p.luid;
                    try {
                        if (ctlGetDeviceProperties(candidate, ref p) != 0 || p.type != 1 || p.vendor != 0x8086) continue;
                        if (device != IntPtr.Zero) throw new InvalidDataException("multiple");
                        device = candidate;
                        result.driver = String.Format("{0}.{1}.{2}.{3}", p.driver >> 48, (p.driver >> 32) & 65535,
                            (p.driver >> 16) & 65535, p.driver & 65535);
                    } finally { Marshal.FreeHGlobal(memory); }
                }
                if (device == IntPtr.Zero) throw new InvalidDataException("adapter");
                var d = Features(device);
                if (d.type != EnumType) throw new InvalidDataException("type " + d.type);
                result.perApp = d.perApp == 1;
                result.live = (d.misc & 16) != 0;
                if (name != "" && !result.perApp) throw new InvalidDataException("scope");
                Override(result, d.mask, expected, change, next => Access(device, name, next));
            } finally { ctlClose(api); }
        } catch (Exception e) {
            result.error = e is InvalidDataException ? e.Message : e.GetType().Name;
            result.mask = 0;
        }
        return result;
    }
}
