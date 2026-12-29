// One transaction per invocation except for the read-only button listener.
// The desktop process owns the pipe, the
// existing Aster task only connects to it. No persistent service or request file.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static partial class Bridge
{
    internal sealed class Request {
        public string kind { get; set; }
        public int[] expected { get; set; }
        public int[] target { get; set; }
        public string app { get; set; }
    }

    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 5 };
    static readonly string Pipe = "Aster.Claw." + Process.GetCurrentProcess().SessionId;
    static readonly string[] Writers = {
        "ClawTweaks", "GoTweaks", "CyanNovaFse", "HandheldCompanion", "MSI_Center_M_Server",
        "MSI.CentralServer", "ClawConfigurator", "McenterLite.Helper"
    };

    internal static bool Model(string maker, string product, string boardMaker, string board)
    {
        return maker.Trim().StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase)
            && boardMaker.Trim().StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase)
            && product.Trim().Equals("Claw 8 EX AI+ CG3EM", StringComparison.OrdinalIgnoreCase)
            && board.Trim().Equals("MS-1T91", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Here()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS")) {
            Func<string,string> get = name => Convert.ToString(key.GetValue(name));
            return Model(get("SystemManufacturer"), get("SystemProductName"), get("BaseBoardManufacturer"), get("BaseBoardProduct"));
        }
    }

    // ProcessName omits the extension. The ClawTweaks helper can start at
    // sign-in even when neither its QAM nor the Game Bar is visible.
    internal static bool IsWriter(string name)
    {
        return string.Equals(name, "XboxGamingBarHelper", StringComparison.OrdinalIgnoreCase)
            || Writers.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    static bool Busy()
    {
        bool busy = false;
        foreach (var process in Process.GetProcesses()) {
            using (process) {
                try {
                    if (IsWriter(process.ProcessName)) busy = true;
                } catch (InvalidOperationException) { /* already exited */ }
            }
        }
        return busy;
    }

    static bool Admin()
    {
        return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static string Execute(string line, bool elevatedPeer)
    {
        try {
            if (!Here()) throw new InvalidDataException("model");
            var r = Json.Deserialize<Request>(line);
            if (r.kind == "buttons" && elevatedPeer && Admin() && r.expected == null && r.target == null && r.app == null)
                return StartButtonRelay();
            if (r.kind == "intel" && !elevatedPeer) {
                int? expected = r.expected == null ? (int?)null : r.expected.Single();
                int? target = r.target == null ? (int?)null : r.target.Single();
                return Json.Serialize(Intel.Run(r.app, expected, target));
            }
            if (r.kind != "read" && r.kind != "fans" && r.kind != "power") throw new InvalidDataException("kind");
            using (var mutex = new Mutex(false, @"Local\Aster.Claw.Transaction")) {
                if (!mutex.WaitOne(0)) throw new InvalidDataException("busy");
                try {
                    bool busy = Busy();
                    bool writable = !busy && Admin();
                    using (var bus = new Acpi()) {
                        var ec = new Firmware(bus);
                        if (r.kind != "read" && writable)
                            return Json.Serialize(ec.Apply(r.kind == "fans", r.expected, r.target));
                        var state = ec.Snapshot(writable);
                        if (busy) state.error = "busy";
                        else if (!writable) state.error = "rights";
                        return Json.Serialize(state);
                    }
                } finally { mutex.ReleaseMutex(); }
            }
        } catch (System.Management.ManagementException e) {
            return Json.Serialize(new { error = e.ErrorCode == System.Management.ManagementStatus.AccessDenied ? "denied" : "ManagementException" });
        } catch (UnauthorizedAccessException) {
            return Json.Serialize(new { error = "denied" });
        } catch (Exception e) {
            return Json.Serialize(new { error = e is InvalidDataException ? e.Message : e.GetType().Name });
        }
    }

    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder name, ref int length);

    static void CheckPeer(PipeStream pipe, bool server)
    {
        int pid;
        if (!(server ? GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid)
                     : GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid))) throw new IOException();
        using (var peer = Process.GetProcessById(pid))
        using (var process = OpenProcess(0x1000, false, pid)) {
            int length = 32768;
            var name = new StringBuilder(length);
            if (peer.SessionId != Process.GetCurrentProcess().SessionId ||
                !QueryFullProcessImageName(process, 0, name, ref length) ||
                !String.Equals(name.ToString(), typeof(Bridge).Assembly.Location, StringComparison.OrdinalIgnoreCase))
                throw new IOException();
        }
    }

    static string Receive(Stream stream)
    {
        var b = new byte[4096];
        for (int i = 0; i < b.Length; i++) {
            int next = stream.ReadByte();
            if (next == 10) return Encoding.UTF8.GetString(b, 0, i);
            if (next < 0) break;
            b[i] = (byte)next;
        }
        throw new IOException();
    }

    static void Send(Stream stream, string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    static void Serve()
    {
        if (Admin()) Exchange(line => Execute(line, true));
    }

    internal static void Exchange(Func<string, string> handle)
    {
        // An elevated client must never give an unelevated server an impersonation token.
        using (var peer = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification)) {
            peer.Connect(500);
            CheckPeer(peer, true);
            Send(peer, handle(Receive(peer)));
        }
    }

    static NamedPipeServerStream LocalServer(string name)
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
        // An event subscription and a profile read can start together on wake.
        // Only retry reserving the endpoint, never a request sent to the device.
        for (int attempt = 0; ; ++attempt) {
            try {
                return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 4096, 4096, acl);
            } catch (IOException) {
                if (name != Pipe || attempt >= 60) throw;
                Thread.Sleep(50);
            }
        }
    }

    internal static string Ask(string request)
    {
        using (var pipe = LocalServer(Pipe)) {
            var pending = pipe.BeginWaitForConnection(null, null);
            Console.WriteLine("ready");
            Console.Out.Flush();
            if (!pending.AsyncWaitHandle.WaitOne(5500)) throw new IOException();
            pipe.EndWaitForConnection(pending);
            CheckPeer(pipe, false);
            Send(pipe, request);
            return Receive(pipe);
        }
    }

    public static int Main(string[] args)
    {
        if (args.Length == 1 && (args[0] == "buttons" || args[0] == "buttons-relay"))
            return RunButtons(args[0] == "buttons-relay");
        // Bound both a stalled pipe and an unresponsive WMI provider.
        using (var timeout = new Timer(_ => Environment.Exit(2), null, 15000, Timeout.Infinite)) {
            try {
                string mode = args.Single();
                if (mode == "serve") Serve();
                else {
                    string request = Receive(Console.OpenStandardInput());
                    if (mode == "ask") Console.WriteLine(Ask(request));
                    else if (mode == "direct") Console.WriteLine(Execute(request, false));
                    else return 1;
                }
                return 0;
            } catch (Exception) { return 1; }
        }
    }
}
