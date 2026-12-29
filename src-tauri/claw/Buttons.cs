// One temporary WMI subscription for the verified CG3EM. No EC access, key
// injection, registry changes, driver installation or persistent WMI consumer.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Management;
using System.Security.Principal;
using System.Threading;

internal static partial class Bridge
{
    // ClawConfigurator measured 0x220029 on the 8 EX. The OSD key's 0x58 is
    // a candidate from the Claw family. Accept only these two exact encodings.
    internal static string ButtonName(uint code)
    {
        switch (code) {
            case 0x58: case 0x220058: return "quick";
            case 0x29: case 0x220029: return "center";
            default: return null;
        }
    }

    static void WriteLine(string line)
    {
        Console.WriteLine(line);
        Console.Out.Flush();
    }

    // The Rust owner keeps stdin open. A crashed owner or a closed relay
    // must release the subscription even with no button press in progress.
    static void EndOnDisconnect(Stream stream)
    {
        var guard = new Thread(() => {
            try { stream.ReadByte(); } catch (IOException) { }
            finally { Environment.Exit(0); }
        });
        guard.IsBackground = true;
        guard.Start();
    }

    static bool Denied(Exception ex)
    {
        var wmi = ex as ManagementException;
        return ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005)
            || ex.HResult == unchecked((int)0x80041003)
            || (wmi != null && wmi.ErrorCode == ManagementStatus.AccessDenied);
    }

    static void Subscribe(Action<string> emit)
    {
        var scope = new ManagementScope(@"\\.\root\wmi");
        using (var stopped = new ManualResetEvent(false))
        using (var watcher = new ManagementEventWatcher(scope, new WqlEventQuery("SELECT * FROM MSI_Event"))) {
            var sync = new object();
            var status = (ManagementStatus)0;
            var active = true;
            watcher.EventArrived += (sender, e) => {
                try {
                    object data = e.NewEvent["MSIEvt"];
                    if (!(data is uint) && !(data is int)) return;
                    string key = ButtonName(Convert.ToUInt32(data));
                    if (key == null) return;
                    lock (sync) { if (active) emit(key); }
                } catch (IOException) { Environment.Exit(0); }
                  catch (ManagementException) { }
                  catch (OverflowException) { }
            };
            watcher.Stopped += (sender, e) => {
                lock (sync) {
                    if (active) { status = e.Status; stopped.Set(); }
                }
            };
            try {
                watcher.Start();
                lock (sync) { if (!stopped.WaitOne(0)) emit("listening"); }
                stopped.WaitOne();
                if (status == ManagementStatus.AccessDenied) throw new UnauthorizedAccessException();
                throw new IOException("MSI event provider stopped");
            } finally { lock (sync) { active = false; } }
        }
    }

    static string ButtonPipe { get { return Pipe + ".Buttons"; } }

    // Entered only from the already authenticated and elevated task request.
    // The short task stays available for power and fan transactions.
    static string StartButtonRelay()
    {
        string exe = typeof(Bridge).Assembly.Location;
        var options = new ProcessStartInfo(exe, "buttons-relay") {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)
        };
        using (var child = Process.Start(options)) {
            if (child == null) throw new IOException();
        }
        return "started";
    }

    static int RunButtons(bool relay)
    {
        try {
            if (!Here()) return 1;
            if (relay) {
                if (!Admin()) return 1;
                // This channel only sends fixed notifications. The byte reader
                // detects disconnect; it never deserializes commands.
                using (var peer = new NamedPipeClientStream(".", ButtonPipe, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification)) {
                    peer.Connect(1500);
                    CheckPeer(peer, true);
                    EndOnDisconnect(peer);
                    Subscribe(line => Send(peer, line));
                }
            } else {
                EndOnDisconnect(Console.OpenStandardInput());
                try { Subscribe(WriteLine); }
                catch (Exception ex) {
                    if (Admin() || !Denied(ex)) throw;
                    using (var server = LocalServer(ButtonPipe)) {
                        var wait = server.BeginWaitForConnection(null, null);
                        // Ask uses the original authenticated request channel.
                        if (Ask("{\"kind\":\"buttons\"}") != "started" ||
                            !wait.AsyncWaitHandle.WaitOne(4000)) return 2;
                        server.EndWaitForConnection(wait);
                        CheckPeer(server, false);
                        while (true) {
                            string line = Receive(server);
                            if (line != "quick" && line != "center" && line != "listening") return 2;
                            WriteLine(line);
                        }
                    }
                }
            }
        } catch (Exception) { return 2; }
        return 0;
    }
}
