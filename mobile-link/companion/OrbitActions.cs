using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace OrbitLink {
    // Invoked only for the locally verified 7.8.29 parent. No process launch,
    // input synthesis, controller token, arbitrary URL or network setting.
    public static class OrbitActions {
        const string Caption = "ORBIT 7 · 星轨 7.8.29 · 澄境";
        const string RestoreEvent = @"Local\Orbit5.401.Restore";
        const string CheckPage = "https://www.gstatic.com/generate_204";
        const int GW_OWNER = 4, SW_MINIMIZE = 6;
        delegate bool Visitor(IntPtr window, IntPtr context);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visitor, IntPtr context);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, int relation);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int max);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);

        static bool IsMain(IntPtr window, int pid) {
            if (GetWindowThreadProcessId(window,out uint owner)==0 || owner!=pid ||
                GetWindow(window,GW_OWNER)!=IntPtr.Zero || !IsWindowEnabled(window)) return false;
            var text = new StringBuilder(256);
            if (GetWindowText(window,text,text.Capacity)!=Caption.Length || text.ToString()!=Caption) return false;
            text.Clear();
            return GetClassName(window,text,text.Capacity)>0 &&
                text.ToString().StartsWith("WindowsForms10.Window.",StringComparison.Ordinal);
        }
        static bool Shown(IntPtr window) => IsWindowVisible(window) && !IsIconic(window);
        public static bool SetVisible(Process desktop, bool show) {
            // Process.MainWindowHandle cannot find a tray-hidden Orbit window.
            int pid = desktop.Id, matches = 0;
            IntPtr target = IntPtr.Zero;
            if (desktop.HasExited || !EnumWindows((window,unused)=>{
                if (IsMain(window,pid)) { target=window; matches++; }
                return true;
            },IntPtr.Zero) || matches!=1 || desktop.HasExited || !IsMain(target,pid)) return false;
            if (show) {
                // The existing desktop handles waking its own WebView and
                // restoring the previous maximized/fullscreen state.
                using var signal = EventWaitHandle.OpenExisting(RestoreEvent);
                if (!signal.Set()) return false;
            } else if (Shown(target) && !ShowWindowAsync(target,SW_MINIMIZE)) return false;
            var wait = Stopwatch.StartNew();
            do {
                if (desktop.HasExited || !IsMain(target,pid)) return false;
                if (Shown(target)==show) return true;
                Thread.Sleep(40);
            } while (wait.ElapsedMilliseconds<2400);
            return false;
        }

        // Verify the selected loopback port before connecting and the exact
        // accepted socket tuple again before any HTTP CONNECT bytes are sent.
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern int GetExtendedTcpTable([Out] byte[] data, ref int bytes, bool sort, int family, int table, int flags);
        static bool Matches(byte[] data, int bytes, int owner, int port, int client) {
            if (owner<=0 || port<1024 || port>65535 || client<0 || client>65535 ||
                bytes<4 || bytes>data.Length) return false;
            int count = BinaryPrimitives.ReadInt32LittleEndian(data);
            if (count<0 || count>(bytes-4)/24) return false;
            bool found = false;
            for (int n=0; n<count; ++n) {
                // MIB_TCPROW_OWNER_PID. Addresses and ports are in network byte order.
                var row = data.AsSpan(4+n*24,24);
                if (BinaryPrimitives.ReadInt32LittleEndian(row)!=(client==0 ? 2 : 5) ||
                    BinaryPrimitives.ReadUInt16BigEndian(row.Slice(8))!=port) continue;
                if (client!=0 && (BinaryPrimitives.ReadUInt32BigEndian(row.Slice(12))!=0x7f000001 ||
                    BinaryPrimitives.ReadUInt16BigEndian(row.Slice(16))!=client)) continue;
                if (found || BinaryPrimitives.ReadUInt32BigEndian(row.Slice(4))!=0x7f000001 ||
                    BinaryPrimitives.ReadInt32LittleEndian(row.Slice(20))!=owner) return false;
                found = true;
            }
            return found;
        }
        static bool Owned(Process desktop, int port, int client=0) {
            int bytes = 65536;
            for (int n=0; n<4 && bytes>=4 && bytes<=4194304; ++n) {
                byte[] data = new byte[bytes];
                // IPv4, TCP_TABLE_OWNER_PID_LISTENER or TCP_TABLE_OWNER_PID_CONNECTIONS
                int code = GetExtendedTcpTable(data,ref bytes,false,2,client==0 ? 3 : 4,0);
                if (code==122) continue;
                return code==0 && Matches(data,bytes,desktop.Id,port,client) && !desktop.HasExited;
            }
            return false;
        }
        public static async Task<int> Probe(Process desktop, int configuredPort, int systemPort) {
            // The native engine first requests 17897 in automatic mode.
            // Never guess among other listeners (such as a local dashboard).
            int port = configuredPort==0 ? 17897 : configuredPort;
            if (!Owned(desktop,port)) {
                if (configuredPort!=0 || systemPort<1024 || systemPort>65535 ||
                    systemPort==port || !Owned(desktop,systemPort)) return -1;
                port = systemPort;
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            using var handler = new SocketsHttpHandler {
                Proxy = new WebProxy(new Uri("http://127.0.0.1:"+port),false),
                UseProxy = true, UseCookies = false, AllowAutoRedirect = false,
                MaxResponseHeadersLength = 16, ConnectTimeout = TimeSpan.FromSeconds(3),
                ConnectCallback = async (context,cancel) => {
                    if (context.DnsEndPoint.Host!="127.0.0.1" || context.DnsEndPoint.Port!=port)
                        throw new IOException();
                    var socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                    try {
                        await socket.ConnectAsync(IPAddress.Loopback,port,cancel).ConfigureAwait(false);
                        if (!(socket.LocalEndPoint is IPEndPoint local) || !IPAddress.Loopback.Equals(local.Address) ||
                            !Owned(desktop,port,local.Port)) throw new IOException();
                        return new NetworkStream(socket,true);
                    } catch { socket.Dispose(); throw; }
                }
            };
            using var http = new HttpClient(handler,false);
            var watch = Stopwatch.StartNew();
            using var response = await http.GetAsync(CheckPage,HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            return response.StatusCode==HttpStatusCode.NoContent && !desktop.HasExited ?
                (int)Math.Max(1,watch.ElapsedMilliseconds) : -1;
        }
    }
}
