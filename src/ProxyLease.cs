using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    // UI confirmation is the caller's responsibility. Construction and Status
    // never apply a proxy, recover a previous session or change a policy.
    internal sealed partial class ProxyLease
    {
        private const string Blocked = "当前代理使用自动配置、管理策略或不支持的设置，无法安全接管。";
        private const string Changed = "代理设置或恢复记录已变化，已保留现有配置。";
        private const string Pending = "检测到上次的代理恢复记录，请先确认恢复。";
        private const string Failed = "无法安全更新系统代理，请检查当前代理设置。";
        private const string NoBackup = "没有可以恢复的系统代理记录。";
        private const string Already = "此代理已启用，未接管现有设置。";
        private const string PortError = "本机代理端口无效。";
        private const string CheckAgain = "代理状态、备份或确认信息已变化，请重新核对后再归档。";
        private const string ExitChanged = "代理状态、恢复记录或确认信息已变化，请重新核对退出设置。";
        private const string ExitFailed = "未能确认新的退出设置，请在代理页核对。此操作没有改动当前 Windows 系统代理。";
        private const int TicketLifetimeMs = 120000;
        private const int FieldLimit = 65536, FileLimit = 393216;
        private const int Enable = 0, Server = 1, Bypass = 2, Pac = 3, Auto = 4;
        private static readonly string[] Names = { "ProxyEnable", "ProxyServer", "ProxyOverride", "AutoConfigURL", "AutoDetect" };
        private static readonly UnicodeEncoding Utf16 = new UnicodeEncoding(false, false, true);
        private readonly object sync = new object();
        private readonly IHost host;
        private readonly IVault vault;
        private readonly Func<long> milliseconds = () => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        private Record held;
        private IDisposable owner;
        private bool lost;
        private ArchivePreview preview, exitPreview;
        private byte[] handoffState;
        private string handoffKey;
        private bool localRetired;
        // Only the sealed record may outlive the process. A live, ordinary
        // handoff from a local listener keeps its identity check through
        // notification failures, ownership drift and a subsequent Recover.
        private byte[] guardedBlob;
        private Func<bool> guardedReturn;

        private void ForgetReturn()
        {
            guardedBlob=null;
            guardedReturn=null;
        }

        internal ProxyLease(string dataRoot)
        {
            try {
                host = new WindowsHost();
                vault = new UserVault(dataRoot);
            } catch { throw new InvalidOperationException("无法使用本机代理恢复目录。"); }
        }

        // Tests inject all host, storage and protection operations. No call to a
        // native system API is made by the state machine or backup codec.
        internal ProxyLease(IHost host, IVault vault) : this(host, vault, null) { }
        internal ProxyLease(IHost host, IVault vault, Func<long> clock)
        {
            this.host = host;
            this.vault = vault;
            if (clock != null) milliseconds = clock;
        }

        internal interface IHost
        {
            State Read();
            // Atomically compare all guarded values and replace only the two
            // manual proxy values. A rejected transaction makes no changes.
            void Exchange(Raw[] expected, Raw[] replacement);
            void Notify();
        }

        internal interface IVault
        {
            IDisposable Lock(bool create);
            byte[] Read();
            void Create(byte[] value);
            void Remove(byte[] expected);
            void Archive(byte[] expected, Action recheck);
            byte[] Seal(byte[] value);
            byte[] Open(byte[] value);
        }

        // This is a change to a live recovery record, never an operation
        // on the system proxy itself. The caller owns the vault lock.
        internal interface IRetirementVault
        {
            void ReplaceAndArchive(byte[] expected, byte[] replacement, Action recheck);
        }

        // null denotes a missing value, distinct from REG_DWORD zero or REG_SZ
        // containing an empty string. REG_EXPAND_SZ is never expanded on backup.
        internal sealed class Raw
        {
            internal readonly int Kind;
            internal readonly byte[] Bytes;
            internal Raw(int kind, byte[] bytes) { Kind = kind; Bytes = bytes; }
            internal static Raw Dword(int number) { return new Raw(4, BitConverter.GetBytes(number)); }
            internal static Raw Text(string text) { return new Raw(1, Utf16.GetBytes(text + "\0")); }

            internal static string StringOf(Raw field)
            {
                if (field == null) return "";
                if ((field.Kind != 1 && field.Kind != 2) || field.Bytes.Length < 2 ||
                    field.Bytes.Length > FieldLimit || field.Bytes.Length % 2 != 0) return null;
                string text = Utf16.GetString(field.Bytes);
                return text.IndexOf('\0') == text.Length - 1 ? text.Substring(0, text.Length - 1) : null;
            }

            internal static int Flag(Raw field)
            {
                if (field == null) return 0;
                if (field.Kind != 4 || field.Bytes.Length != 4) return -1;
                int value = BitConverter.ToInt32(field.Bytes, 0);
                return value == 0 || value == 1 ? value : -1;
            }

            internal static bool Same(Raw a, Raw b)
            {
                return a == b || (a != null && b != null && a.Kind == b.Kind && a.Bytes.SequenceEqual(b.Bytes));
            }
        }

        internal static bool Equal(Raw[] a, Raw[] b)
        {
            if (a == null || b == null || a.Length != Names.Length || b.Length != Names.Length) return false;
            for (int i = 0; i < Names.Length; ++i)
                if (!Raw.Same(a[i], b[i])) return false;
            return true;
        }

        private static bool ValidFields(Raw[] data)
        {
            return data != null && data.Length == Names.Length && Raw.Flag(data[Enable]) >= 0 &&
                Raw.Flag(data[Auto]) == 0 && Raw.StringOf(data[Pac]) == "" &&
                Raw.StringOf(data[Bypass]) != null && Raw.StringOf(data[Server]) != null;
        }

        private static bool Valid(Raw[] data)
        {
            if (!ValidFields(data)) return false;
            if (Raw.Flag(data[Enable]) == 0) return true;
            string server = Raw.StringOf(data[Server]);
            if (String.IsNullOrWhiteSpace(server) || server.Any(Char.IsControl)) return false;
            // Do not silently take over an active SOCKS, FTP or custom mapping.
            if (server.IndexOf('=') < 0) return server.IndexOf(';') < 0 && server.IndexOf("://", StringComparison.Ordinal) < 0;
            int seen = 0;
            foreach (var entry in server.Split(';')) {
                if (String.IsNullOrWhiteSpace(entry)) continue;
                var parts = entry.Split('=');
                if (parts.Length != 2 || String.IsNullOrWhiteSpace(parts[1])) return false;
                string protocol = parts[0].Trim().ToLowerInvariant();
                int bit = protocol == "http" ? 1 : protocol == "https" ? 2 : 0;
                if (bit == 0 || (seen & bit) != 0) return false;
                seen |= bit;
            }
            return seen != 0;
        }

        internal sealed class State
        {
            internal Raw[] Values;
            internal int Flags, UiFlags;
            internal bool Managed, HasScript;
            internal string EffectiveServer;

            internal bool Manual
            {
                get {
                    // PROXY_TYPE_DIRECT / PROXY_TYPE_PROXY only. In particular,
                    // inactive auto-detection can still be enabled in FLAGS_UI.
                    return !Managed && !HasScript && Flags > 0 && Flags <= 3 && UiFlags > 0 && UiFlags <= 3;
                }
            }

            internal bool Safe { get { return Manual && Valid(Values); } }

            internal bool Effective(Raw[] values)
            {
                bool enabled = Raw.Flag(values[Enable]) == 1;
                return ((Flags & 2) != 0) == enabled && ((UiFlags & 2) != 0) == enabled &&
                    (!enabled || String.Equals(EffectiveServer, Raw.StringOf(values[Server]), StringComparison.Ordinal));
            }

            internal bool Matches(Raw[] values) { return Safe && Equal(Values, values) && Effective(values); }
        }

        private sealed class Record
        {
            internal readonly Raw[] Before, After;
            internal readonly int Port;
            internal byte[] Blob;
            // In-memory only. A timed lease must compare against the first
            // effective view after Notify, not a later listener handshake.
            internal int SettledFlags,SettledUiFlags;

            internal Record(Raw[] values, int port)
            {
                if (port < 1 || port > 65535 || !Valid(values)) throw new InvalidDataException();
                string local = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                Before = values;
                Port = port;
                After = (Raw[])values.Clone();
                After[Enable] = Raw.Dword(1);
                After[Server] = Raw.Text("http=" + local + ";https=" + local);
            }

            // A crash between the commit and WinINet notification may leave
            // the runtime at the other end of this exact transition.
            internal bool Recoverable(State state)
            {
                return state.Safe && (Equal(state.Values, Before) || Equal(state.Values, After)) &&
                    (state.Effective(Before) || state.Effective(After));
            }
        }

        private const int Version = 0x314C524F; // ORL1
        private byte[] Encode(Record record)
        {
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes)) {
                try {
                    writer.Write(Version);
                    writer.Write(record.Port);
                    foreach (var field in record.Before) {
                        writer.Write(field == null ? 0 : field.Kind);
                        if (field == null) continue;
                        writer.Write(field.Bytes.Length);
                        writer.Write(field.Bytes);
                    }
                    writer.Flush();
                    byte[] plain = bytes.ToArray();
                    try { return vault.Seal(plain); }
                    finally { Array.Clear(plain, 0, plain.Length); }
                } finally { Array.Clear(bytes.GetBuffer(), 0, (int)bytes.Length); }
            }
        }

        private Record Decode(byte[] blob)
        {
            if (blob == null || blob.Length == 0 || blob.Length > FileLimit) throw new InvalidDataException();
            byte[] plain = vault.Open(blob);
            try {
                using (var bytes = new MemoryStream(plain, false))
                using (var reader = new BinaryReader(bytes)) {
                    if (reader.ReadInt32() != Version) throw new InvalidDataException();
                    int port = reader.ReadInt32();
                    var fields = new Raw[Names.Length];
                    for (int i = 0; i < fields.Length; ++i) {
                        int kind = reader.ReadInt32();
                        if (kind == 0) continue;
                        int count = reader.ReadInt32();
                        if (count < 0 || count > FieldLimit || bytes.Length - bytes.Position < count) throw new InvalidDataException();
                        fields[i] = new Raw(kind, reader.ReadBytes(count));
                    }
                    if (bytes.Position != bytes.Length) throw new InvalidDataException();
                    var record = new Record(fields, port) { Blob = blob };
                    if (Equal(record.Before, record.After)) throw new InvalidDataException();
                    return record;
                }
            } finally { Array.Clear(plain, 0, plain.Length); }
        }

        private sealed class Rejected : Exception { internal Rejected(string text) : base(text) { } }

        private static InvalidOperationException Error(Exception error)
        {
            // Only our own fixed messages can cross the host/UI boundary.
            return new InvalidOperationException(error is Rejected ? error.Message : Failed);
        }

        private static bool SameBlob(byte[] a, byte[] b)
        {
            return a != null && b != null && a.SequenceEqual(b);
        }

        partial void ReleaseRescue();

        private void Drop()
        {
            ReleaseRescue();
            var guard = owner;
            owner = null;
            held = null;
            exitPreview = null;
            localRetired = false;
            if (guard != null) guard.Dispose();
        }

        // A waiting handoff permits exactly one observed change, from the
        // reviewed external proxy to a particular disabled snapshot. Retain
        // only the sequence number and digest, never a second set of settings.
        private long handoffRevision;
        private byte[] handoffSuccessor;

        private bool OnlyReviewChange(long revision, byte[] digest)
        {
            return handoffRevision==revision+1 && SameBlob(handoffSuccessor,digest);
        }

        private void ForgetReview(byte[] successor=null)
        {
            ++handoffRevision;
            handoffSuccessor=successor;
            handoffKey=null;
            handoffState=null;
        }

        // A changed address, bypass or effective WinINet view can still
        // have the same coarse status ("off" or "external"). Once we
        // observe that change, going back to A must not revive a pending
        // handoff that was authorized for A before the change.
        private void ObserveReview(byte[] digest)
        {
            // Between invalidation and minting the next key we must still
            // remember every real transition, including off -> on -> off.
            var prior=handoffState??handoffSuccessor;
            if(prior!=null&&!SameBlob(prior,digest))ForgetReview(digest);
        }

        private State ReadForReview()
        {
            try {
                var state=host.Read();
                if(handoffState!=null||handoffSuccessor!=null){
                    ObserveReview(state.Matches(state.Values)?StateDigest(state,null):null);
                }
                return state;
            } catch { ForgetReview(); throw; }
        }

        private string Inspect()
        {
            if (held != null) {
                try {
                    if (SameBlob(vault.Read(), held.Blob) && host.Read().Matches(held.After)) return "owned";
                } catch { ReleaseRescue(); return "conflict"; }
                // Observed drift permanently ends implicit restore authority.
                lost = true;
                Drop();
            }
            byte[] blob = vault.Read();
            if (blob != null) {
                using (vault.Lock(false)) {
                    if (!SameBlob(vault.Read(), blob)) return "conflict";
                    return Decode(blob).Recoverable(host.Read()) ? "recoverable" : "conflict";
                }
            }
            if (lost) return "conflict";
            try {
                State state = ReadForReview();
                if (!state.Matches(state.Values)) return "unsupported";
                return Raw.Flag(state.Values[Enable]) == 1 ? "external" : "off";
            } catch { return "unsupported"; }
        }

        internal string Status
        {
            get {
                lock (sync) {
                    try {
                        var status = Inspect();
                        if(status!="off"&&status!="external")ForgetReview();
                        if (status != "conflict") preview = null;
                        if (status != "owned") exitPreview = null;
                        return status;
                    } catch { ForgetReview(); preview = exitPreview = null; return "conflict"; }
                }
            }
        }

        internal bool Owned { get { return Status == "owned"; } }
        internal bool LocalRetired { get { lock(sync) return held != null && localRetired; } }

        // Read-only proof for one TUN trial. A matching loopback address alone
        // is insufficient: keep the exact live record, vault lock and WinINet
        // view. Restoring and reacquiring the same port revokes this proof.
        internal Func<bool> PreserveForTun(int port)
        {
            lock (sync) {
                var record=held;
                if(record==null || owner==null || lost || record.Port!=port)return null;
                Func<byte[]> read=delegate {
                    if(held!=record || owner==null || lost)return null;
                    var stored=vault.Read();
                    var state=host.Read();
                    if(!SameBlob(stored,record.Blob) || !state.Matches(record.After)){
                        lost=true;
                        Drop();
                        return null;
                    }
                    return state.Flags==state.UiFlags?StateDigest(state,stored):null;
                };
                byte[] initial;
                try {
                    initial=read();
                    if(initial==null)return null;
                    CheckRecord(record,record.Blob);
                } catch {return null;}
                bool valid=true;
                return delegate {
                    lock(sync){
                        try{return valid=valid&&SameBlob(initial,read());}
                        catch{return valid=false;}
                    }
                };
            }
        }

        internal static bool ScriptActive(int flags,int uiFlags)
        {
            // PROXY_TYPE_AUTO_PROXY_URL in either the effective or UI flags.
            return ((flags|uiFlags)&4)!=0;
        }

        // Only a fully understood, explicit host:port can rule out an old
        // listener without DNS. Reject the old port even on an unfamiliar host:
        // a host alias could resolve to loopback or to this machine.
        private static bool OtherEndpoint(string endpoint, int port)
        {
            int colon = endpoint.LastIndexOf(':');
            if (colon <= 0 || colon == endpoint.Length - 1) return false;
            string number = endpoint.Substring(colon + 1);
            int parsed;
            if (number.Length > 5 || number[0] == '0' || number.Any(c => c < '0' || c > '9') ||
                !Int32.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) ||
                parsed > 65535 || parsed == port) return false;
            string name = endpoint.Substring(0, colon);
            if (name.Length > 253) return false;
            IPAddress address;
            if (name[0] == '[') {
                return name.Length >= 4 && name[name.Length-1] == ']' &&
                    name.Substring(1,name.Length-2).All(c => Uri.IsHexDigit(c) || c == ':' || c == '.') &&
                    IPAddress.TryParse(name.Substring(1, name.Length-2), out address) &&
                    address.AddressFamily == AddressFamily.InterNetworkV6;
            }
            if (IPAddress.TryParse(name, out address))
                return address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == name;
            if (name.All(c => c == '.' || (c >= '0' && c <= '9'))) return false;
            foreach (string label in name.Split('.')) {
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length-1] == '-')
                    return false;
                foreach (char c in label)
                    if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') &&
                        !(c >= '0' && c <= '9') && c != '-') return false;
            }
            return true;
        }

        private static bool OtherServers(string server, int port)
        {
            if (server.Length == 0 || server.Any(Char.IsControl)) return false;
            if (!server.Contains("=")) return OtherEndpoint(server.Trim(' '), port);
            string[] entries = server.Split(';');
            int seen = 0;
            for (int i = 0; i < entries.Length; i++) {
                string entry = entries[i].Trim(' ');
                if (i == entries.Length - 1 && entry.Length == 0) break;
                int separator = entry.IndexOf('=');
                if (separator <= 0) return false;
                int bit;
                switch (entry.Substring(0, separator).Trim(' ').ToLowerInvariant()) {
                    case "http": bit = 1; break;
                    case "https": bit = 2; break;
                    case "ftp": bit = 4; break;
                    case "socks": bit = 8; break;
                    default: return false;
                }
                if ((seen & bit) != 0 || !OtherEndpoint(entry.Substring(separator+1).Trim(' '), port)) return false;
                seen |= bit;
            }
            return seen != 0;
        }

        // Do not resolve aliases or accept shorthand IPv4, a protocol list
        // with different targets, or the port currently owned by this lease.
        private static bool OldLocalServer(Record record)
        {
            if (Raw.Flag(record.Before[Enable]) != 1) return false;
            string endpoint = Raw.StringOf(record.Before[Server]);
            if (String.IsNullOrEmpty(endpoint) || endpoint.Length > 64 || endpoint.Any(c => c < '!' || c > '~'))
                return false;
            if (endpoint.Contains("=")) {
                string[] entries = endpoint.Split(';');
                if (entries.Length != 2 && !(entries.Length == 3 && entries[2] == "")) return false;
                string a = entries[0], b = entries[1];
                if (a.StartsWith("https=", StringComparison.OrdinalIgnoreCase)) {
                    a = entries[1];
                    b = entries[0];
                }
                if (!a.StartsWith("http=", StringComparison.OrdinalIgnoreCase) ||
                    !b.StartsWith("https=", StringComparison.OrdinalIgnoreCase) ||
                    a.Substring(5) != b.Substring(6)) return false;
                endpoint = a.Substring(5);
            }
            return (endpoint.StartsWith("127.0.0.1:", StringComparison.Ordinal) ||
                endpoint.StartsWith("[::1]:", StringComparison.Ordinal)) && OtherEndpoint(endpoint, record.Port);
        }

        private static bool OnlySwitchOff(State state, Record record)
        {
            if (state.Flags != 1 || state.UiFlags != 1) return false;
            var disabled = (Raw[])record.After.Clone();
            disabled[Enable] = Raw.Dword(0);
            return state.Matches(disabled) && (state.EffectiveServer == "" ||
                state.EffectiveServer == Raw.StringOf(record.After[Server]));
        }

        // Archiving does not write Windows settings or authorize a new takeover.
        // A disabled switch can leave our exact address in the editor. Accept
        // that single change only when both WinINet views also say DIRECT.
        private static bool CanArchive(State state, Record record)
        {
            if (!state.Manual || state.Flags != state.UiFlags || !ValidFields(state.Values) || !state.Effective(state.Values) ||
                Equal(state.Values, record.Before) || Equal(state.Values, record.After) ||
                Raw.StringOf(state.Values[Bypass]).Any(Char.IsControl)) return false;
            string server = Raw.StringOf(state.Values[Server]);
            if (state.EffectiveServer != "" && state.EffectiveServer != server) return false;
            if (OnlySwitchOff(state, record)) return true;
            if (server.Length == 0) return Raw.Flag(state.Values[Enable]) == 0;
            return OtherServers(server, record.Port);
        }

        // The renderer receives a random, short-lived token. Bind it to the
        // exact ciphertext, registry bytes and WinINet state without keeping
        // another plaintext settings snapshot alive while the dialog is open.
        private sealed class ArchivePreview
        {
            internal readonly string Ticket = Guid.NewGuid().ToString("N");
            private readonly byte[] fingerprint;
            private readonly long issued;

            internal ArchivePreview(byte[] snapshot, long now) { fingerprint = snapshot; issued = now; }
            internal bool Fresh(long now) { return now >= issued && now - issued < TicketLifetimeMs; }
            internal bool Matches(byte[] snapshot, long now)
            {
                return Fresh(now) && SameBlob(snapshot, fingerprint);
            }
        }

        private byte[] ArchiveSnapshot(Record record, out bool manualOff)
        {
            var state = host.Read();
            if (!CanArchive(state, record)) throw new Rejected(CheckAgain);
            manualOff = state.Flags == 1 && Raw.Flag(state.Values[Enable]) == 0;
            return StateDigest(state,record.Blob);
        }

        private static byte[] StateDigest(State state,byte[] blob)
        {
            using (var hash = SHA256.Create())
            using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            using (var writer = new BinaryWriter(stream, Utf16, true)) {
                writer.Write(blob==null?0:blob.Length);
                if(blob!=null)writer.Write(blob);
                foreach (var field in state.Values) {
                    writer.Write(field == null ? 0 : field.Kind);
                    if (field == null) continue;
                    writer.Write(field.Bytes.Length);
                    writer.Write(field.Bytes);
                }
                writer.Write(state.Flags);
                writer.Write(state.UiFlags);
                writer.Write(state.EffectiveServer??"");
                writer.Flush();
                stream.FlushFinalBlock();
                return hash.Hash;
            }
        }

        private void CheckRecord(Record record, byte[] stored)
        {
            if (!SameBlob(stored, record.Blob)) throw new Rejected(ExitChanged);
            var saved = Decode(stored);
            if (saved.Port != record.Port || !Equal(saved.Before, record.Before) || !Equal(saved.After, record.After))
                throw new Rejected(ExitChanged);
        }

        private byte[] LocalExitSnapshot(Record record, bool authenticate)
        {
            if (record == null || record != held || owner == null || lost || localRetired ||
                !(vault is IRetirementVault) || !OldLocalServer(record)) return null;
            var stored = vault.Read();
            var state = host.Read();
            if (!SameBlob(stored, record.Blob) || !state.Matches(record.After)) {
                // Just as in Inspect, observing drift ends silent restore rights.
                lost = true;
                Drop();
                throw new Rejected(ExitChanged);
            }
            if (state.Flags != state.UiFlags) throw new Rejected(ExitChanged);
            if (authenticate) CheckRecord(record, stored);
            return StateDigest(state, stored);
        }

        internal string LocalExitTicket()
        {
            lock (sync) {
                try {
                    // Reuse the ticket only while the exact sealed bytes, policy
                    // and effective settings still match this live ownership.
                    var snapshot = LocalExitSnapshot(held, false);
                    if (snapshot == null) { exitPreview = null; return ""; }
                    long now = milliseconds();
                    if (exitPreview == null || !exitPreview.Matches(snapshot, now)) {
                        CheckRecord(held, held.Blob);
                        exitPreview = new ArchivePreview(snapshot, now);
                    }
                    return exitPreview.Ticket;
                } catch { exitPreview = null; return ""; }
            }
        }

        // A storage error may arrive after the atomic rename. Never let the
        // in-memory undo target disagree with the record used after a crash.
        private void ResolveReplacement(Record previous, Record next)
        {
            if (held == null) return;
            try {
                var current = vault.Read();
                bool changed = SameBlob(current, next.Blob);
                if ((changed || SameBlob(current, previous.Blob)) && host.Read().Matches(previous.After)) {
                    held = changed ? next : previous;
                    localRetired = changed;
                    if(changed)ForgetReturn();
                    return;
                }
            } catch { }
            lost = true;
            Drop();
        }

        internal void RetireLocal(string ticket, bool confirmed)
        {
            lock (sync) {
                var previous = held;
                Record next = null;
                bool publishing = false;
                try {
                    var request = exitPreview;
                    if (request == null || request.Ticket != ticket) throw new Rejected(ExitChanged);
                    exitPreview = null;
                    if (!confirmed || !request.Fresh(milliseconds())) throw new Rejected(ExitChanged);
                    Action verify = delegate {
                        if (!request.Matches(LocalExitSnapshot(previous, true), milliseconds()))
                            throw new Rejected(ExitChanged);
                    };
                    verify();
                    var disabled = (Raw[])previous.Before.Clone();
                    disabled[Enable] = Raw.Dword(0);
                    next = new Record(disabled, previous.Port);
                    if (!Equal(next.After, previous.After)) throw new Rejected(ExitChanged);
                    next.Blob = Encode(next);
                    CheckRecord(next, next.Blob);
                    publishing = true;
                    ((IRetirementVault)vault).ReplaceAndArchive(previous.Blob, next.Blob, verify);
                    CheckRecord(next, vault.Read());
                    if (!host.Read().Matches(next.After)) throw new Rejected(ExitChanged);
                    held = next;
                    localRetired = true;
                    ForgetReturn();
                } catch (Exception error) {
                    if (publishing) ResolveReplacement(previous, next);
                    if (error is Rejected) throw Error(error);
                    throw new InvalidOperationException(ExitFailed);
                }
            }
        }

        internal string ArchiveTicket()
        {
            bool ignored;
            return ArchiveTicket(out ignored);
        }

        internal string ArchiveTicket(out bool manualOff)
        {
            manualOff = false;
            lock (sync) {
                try {
                    // A status check must first establish loss of ownership.
                    // Read-only inspection never creates a gate or a record.
                    if (held != null) throw new Rejected(CheckAgain);
                    using (vault.Lock(false)) {
                        var record = Decode(vault.Read());
                        bool disabled;
                        byte[] snapshot = ArchiveSnapshot(record, out disabled);
                        if (!SameBlob(vault.Read(), record.Blob)) throw new Rejected(CheckAgain);
                        long now = milliseconds();
                        if (preview == null || !preview.Matches(snapshot, now))
                            preview = new ArchivePreview(snapshot, now);
                        manualOff = disabled;
                        return preview.Ticket;
                    }
                } catch { preview = null; return ""; }
            }
        }

        internal void Archive(string ticket, bool confirmed)
        {
            lock (sync) {
                try {
                    var request = preview;
                    if (request == null || request.Ticket != ticket) throw new Rejected(CheckAgain);
                    preview = null;
                    if (!confirmed || held != null || !request.Fresh(milliseconds())) throw new Rejected(CheckAgain);
                    using (vault.Lock(true)) {
                        var record = Decode(vault.Read());
                        Action verify = delegate {
                            bool ignored;
                            if (!request.Matches(ArchiveSnapshot(record, out ignored), milliseconds())) throw new Rejected(CheckAgain);
                        };
                        verify();
                        vault.Archive(record.Blob, verify);
                        ForgetReturn();
                        lost = false;
                    }
                } catch (Rejected problem) { throw Error(problem); }
                catch { throw new InvalidOperationException("无法归档旧的代理恢复记录，请检查后重试。"); }
            }
        }

        internal void Acquire(int port)
        {
            Acquire(port,false);
        }

        // An opt-in login resume may never replace an existing proxy. Check
        // inside the same transaction that snapshots and exchanges the state.
        internal void AcquireIfOff(int port)
        {
            Acquire(port,true);
        }

        private byte[] ReviewDigest(string expected,bool displayOnly=false)
        {
            try{
                using(vault.Lock(false)){
                    if(vault.Read()!=null)throw new Rejected(Pending);
                    var state=host.Read();
                    if(!state.Matches(state.Values))throw new Rejected(Blocked);
                    var digest=StateDigest(state,null);
                    ObserveReview(digest);
                    if((Raw.Flag(state.Values[Enable])==1)!=(expected=="external")){
                        // Stale render request. Refuse the reader without
                        // erasing a newer review of the exact same state.
                        if(displayOnly)return null;
                        throw new Rejected(Changed);
                    }
                    return digest;
                }
            }catch{ForgetReview();throw;}
        }

        // This is a local change marker, not permission to write. The user
        // may have reviewed proxy A while proxy B is now also "external".
        // Only a random identifier, never a registry fingerprint or address,
        // is shared with the renderer. The short-lived grant is issued below.
        internal string TakeoverKey(string expected)
        {
            lock(sync){
                try{
                    if(held==null&&!lost&&(expected=="external"||expected=="off")){
                        var digest=ReviewDigest(expected,true);
                        if(digest==null)return "";
                        if(handoffState==null){
                            handoffKey=Guid.NewGuid().ToString("N");
                            handoffState=digest;
                        }
                        return handoffKey;
                    }
                }catch{/* Never return a stale marker when reading failed. */}
                ForgetReview();return "";
            }
        }

        // Bind the user's decision to this exact registry and WinINet view
        // before the network check. No write lock or settings are held during
        // the check. The one-shot continuation never leaves this process.
        internal Action PrepareTakeover(int port,string expected,bool onlyWhenOff,string reviewed=null,
                                        Func<bool,bool> trialGuard=null,Func<bool> priorReady=null)
        {
            lock(sync) {
                try {
                    if(port<1||port>65535)throw new Rejected(PortError);
                    if(held!=null||lost||expected!="off"&&(expected!="external"||onlyWhenOff))
                        throw new Rejected(Changed);
                    byte[] digest=ReviewDigest(expected);
                    if(reviewed!=null && (reviewed.Length!=32||reviewed!=handoffKey||handoffState==null))
                        throw new Rejected(Changed);
                    long issued=milliseconds();
                    bool used=false;
                    return delegate {
                        lock(sync) {
                            if(used)throw new InvalidOperationException(Changed);
                            used=true;
                            long now=milliseconds();
                            if(now<issued||now-issued>20000||(reviewed!=null&&reviewed!=handoffKey))
                                throw new InvalidOperationException(Changed);
                            Acquire(port,onlyWhenOff,digest,trialGuard,priorReady);
                        }
                    };
                } catch(Exception error) { throw Error(error); }
            }
        }

        private void Acquire(int port,bool onlyWhenOff,byte[] expected=null,Func<bool,bool> trialGuard=null,
                             Func<bool> priorReady=null)
        {
            lock (sync) {
                try {
                    if (port < 1 || port > 65535) throw new Rejected(PortError);
                    if (held != null) {
                        if (onlyWhenOff || expected!=null) throw new Rejected(Changed);
                        if (Inspect() != "owned") throw new Rejected(Changed);
                        if (held.Port == port) return;
                        throw new Rejected("请先恢复原代理，再更改接管端口。");
                    }
                    if (lost) throw new Rejected(Changed);
                    try { Take(port,onlyWhenOff,expected,trialGuard,priorReady); }
                    catch { ForgetReview(); throw; }
                } catch (Exception error) { throw Error(error); }
            }
        }

        private void Take(int port,bool onlyWhenOff,byte[] expected,Func<bool,bool> trialGuard,Func<bool> priorReady)
        {
            IDisposable guard = vault.Lock(true);
            try {
                if (vault.Read() != null) throw new Rejected(Pending);
                var original = ReadForReview();
                if (!original.Matches(original.Values)) throw new Rejected(Blocked);
                if(expected!=null&&!SameBlob(expected,StateDigest(original,null)))throw new Rejected(Changed);
                if (onlyWhenOff && Raw.Flag(original.Values[Enable])!=0)
                    throw new Rejected("已有其他程序接管系统代理，星轨已跳过自动接管。");
                var record = new Record(original.Values, port);
                if (Equal(record.Before, record.After)) throw new Rejected(Already);
                ForgetReview();
                record.Blob = Encode(record);
                // A durable, authenticated, strictly decoded backup precedes
                // the first write. Existing recovery records are never replaced.
                vault.Create(record.Blob);
                bool committed = false;
                try {
                    byte[] saved = vault.Read();
                    if (!SameBlob(saved, record.Blob) || !Equal(Decode(saved).Before, record.Before))
                        throw new Rejected(Changed);
                    var latest=host.Read();
                    if (!latest.Matches(record.Before) ||
                        expected!=null&&!SameBlob(expected,StateDigest(latest,null)))throw new Rejected(Changed);
                    if (priorReady!=null&&!priorReady())throw new Rejected(Changed);
                    if (trialGuard!=null&&!trialGuard(false))throw new Rejected(Changed);
                    // The final authorization can query the listener or the
                    // login grant. Do not rely on a journal read from before
                    // those callbacks when committing the guarded exchange.
                    if(trialGuard!=null||priorReady!=null){
                        var confirmed=host.Read();
                        if(!confirmed.Matches(record.Before)||confirmed.Flags!=latest.Flags||
                            confirmed.UiFlags!=latest.UiFlags||confirmed.EffectiveServer!=latest.EffectiveServer)
                            throw new Rejected(Changed);
                    }
                    if(!SameBlob(vault.Read(),record.Blob))throw new Rejected(Changed);
                    host.Exchange(record.Before, record.After);
                    committed = true;
                    guardedBlob=priorReady==null?null:record.Blob;
                    guardedReturn=priorReady;
                    host.Notify();
                    var settled=host.Read();
                    if (!settled.Matches(record.After) || !SameBlob(vault.Read(), record.Blob))
                        throw new Rejected(Changed);
                    record.SettledFlags=settled.Flags;
                    record.SettledUiFlags=settled.UiFlags;
                    held = record;
                    exitPreview = null;
                    localRetired = false;
                    owner = guard;
                    guard = null;
                } catch {
                    try {
                        // An interrupted notification can require undo before
                        // ownership is published. Only the prior listener is a
                        // condition for rollback, never a canceled start token.
                        if (committed) Undo(record,false,trialGuard==null?null:
                            new Func<State,bool>(state=>trialGuard(true)));
                        else vault.Remove(record.Blob);
                    } catch { throw new Rejected("未能完成代理接管，请检查系统设置和恢复记录。"); }
                    throw;
                }
            } finally { if (guard != null) guard.Dispose(); }
        }

        private void Undo(Record record, bool live = false, Func<State,bool> stillAuthorized = null)
        {
            if (!SameBlob(vault.Read(), record.Blob)) throw new Rejected(Changed);
            var active = host.Read();
            // A successfully notified live lease must still match at both layers.
            // Only a failed acquisition or explicitly confirmed crash recovery
            // can legitimately be between the commit and its notification.
            if (live ? !active.Matches(record.After) : !record.Recoverable(active))
                throw new Rejected(Changed);
            if (stillAuthorized != null && !stillAuthorized(active)) throw new Rejected(Changed);
            bool local=guardedReturn!=null&&SameBlob(record.Blob,guardedBlob);
            if(local&&!guardedReturn())
                throw new Rejected(live?"原代理的监听进程已变化或无法核实。请检查原代理，或确认退出时停用旧代理。":
                    "原代理的监听进程已变化或无法核实，未恢复到该端口。请核对 Windows 代理和恢复记录。");
            if(stillAuthorized!=null||local){
                var current=host.Read();
                if(!current.Safe || !Equal(current.Values,active.Values) || current.Flags!=active.Flags ||
                    current.UiFlags!=active.UiFlags || current.EffectiveServer!=active.EffectiveServer)
                    throw new Rejected(Changed);
            }
            if(!SameBlob(vault.Read(),record.Blob))throw new Rejected(Changed);
            if (Equal(active.Values, record.After)) host.Exchange(record.After, record.Before);
            // Also retry a notification interrupted after a previous restore.
            host.Notify();
            if (!host.Read().Matches(record.Before)) throw new Rejected(Changed);
            vault.Remove(record.Blob);
            ForgetReturn();
        }

        internal void Restore()
        {
            RestoreIf(null);
        }

        internal void RestoreIf(Func<bool> confirmed)
        {
            lock (sync) {
                try {
                    if (held == null) {
                        if (lost) throw new Rejected(Changed);
                        return; // Never automatically recover another session.
                    }
                    try { Undo(held, true,confirmed==null?null:new Func<State,bool>(state=>confirmed())); }
                    catch {
                        try {
                            if (!host.Read().Matches(held.After) || !SameBlob(vault.Read(), held.Blob)) {
                                lost = true;
                                Drop();
                            }
                        } catch { }
                        throw;
                    }
                    Drop();
                    lost = false;
                } catch (Exception error) { throw Error(error); }
            }
        }

        // A different client may have put Windows back exactly as it was.
        // Keep an encrypted archive, without exchanging registry values or
        // notifying WinINet. A partially restored record still needs Recover.
        internal bool ReconcileRestored()
        {
            lock (sync) {
                if (held != null) return false;
                try {
                    byte[] original = vault.Read();
                    if (original == null) return false;
                    using (vault.Lock(true)) {
                        var record = Decode(original);
                        Action check = delegate {
                            State state = host.Read();
                            if (!state.Matches(record.Before) || state.Flags != state.UiFlags ||
                                !SameBlob(vault.Read(), original)) throw new Rejected(Changed);
                            string server = Raw.StringOf(record.Before[Server]);
                            // After an explicit archive and reconnect, the saved
                            // OFF state can already contain this exact address.
                            if ((server.Length != 0 && !OtherServers(server, record.Port) &&
                                 !OnlySwitchOff(state, record)) ||
                                (state.EffectiveServer != "" && state.EffectiveServer != server))
                                throw new Rejected(Changed);
                        };
                        check();
                        vault.Archive(original, check);
                        ForgetReturn();
                        lost = false;
                        preview = null;
                        return true;
                    }
                } catch { return false; }
            }
        }

        internal void Recover()
        {
            RecoverIf(null);
        }

        private void RecoverIf(Func<Record,bool> verify)
        {
            lock (sync) {
                try {
                    if (held != null) throw new Rejected("本次接管尚未结束，请使用恢复原代理。");
                    using (vault.Lock(true)) {
                        byte[] blob = vault.Read();
                        if (blob == null) throw new Rejected(NoBackup);
                        var saved=Decode(blob);
                        Undo(saved,false,verify==null?null:new Func<State,bool>(state=>verify(saved)));
                        lost = false;
                    }
                } catch (Exception error) { throw Error(error); }
            }
        }

        private sealed class UserVault : IVault, IRetirementVault
        {
            private readonly string root, file, gate;
            private readonly byte[] context;

            internal UserVault(string dataRoot)
            {
                if (String.IsNullOrWhiteSpace(dataRoot) || !Path.IsPathRooted(dataRoot)) throw new InvalidDataException();
                root = Path.GetFullPath(dataRoot);
                if (root.Length < 3 || root[1] != ':' || root[2] != '\\' ||
                    new DriveInfo(Path.GetPathRoot(root)).DriveType != DriveType.Fixed) throw new InvalidDataException();
                file = Path.Combine(root, "proxy-lease-v1.dpapi");
                gate = file + ".lock";
                context = Encoding.UTF8.GetBytes("Orbit/ProxyLease/1|" + Environment.MachineName + "|" + file.ToUpperInvariant());
            }

            public byte[] Seal(byte[] value) { return ProtectedData.Protect(value, context, DataProtectionScope.CurrentUser); }
            public byte[] Open(byte[] value) { return ProtectedData.Unprotect(value, context, DataProtectionScope.CurrentUser); }

            private static void Local(string path)
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            }

            public IDisposable Lock(bool create)
            {
                try {
                    if (create) Directory.CreateDirectory(root);
                    Local(root);
                    if (!create) {
                        Local(gate);
                        return new FileStream(gate, FileMode.Open, FileAccess.Read, FileShare.None);
                    }
                    if (File.Exists(gate)) Local(gate);
                    return new FileStream(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.None, 4096, FileOptions.DeleteOnClose);
                } catch (FileNotFoundException) { if (!create) return null; throw; }
                catch (DirectoryNotFoundException) { if (!create) return null; throw; }
            }

            public byte[] Read() { return ReadLocal(file); }

            private byte[] ReadLocal(string path)
            {
                try {
                    Local(root);
                    Local(path);
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var input = new BinaryReader(stream)) {
                        long count = stream.Length;
                        if (count <= 0 || count > FileLimit) throw new InvalidDataException();
                        byte[] data = input.ReadBytes((int)count);
                        if (data.Length != count) throw new EndOfStreamException();
                        return data;
                    }
                } catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
            }

            public void Create(byte[] value)
            {
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                bool created = false;
                try {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 4096, FileOptions.WriteThrough)) {
                        created = true;
                        stream.Write(value, 0, value.Length);
                        stream.Flush(true);
                    }
                    File.Move(temporary, file); // same directory, no replacement
                    created = false;
                } finally { if (created) File.Delete(temporary); }
            }

            public void Remove(byte[] expected)
            {
                if (!SameBlob(Read(), expected)) throw new InvalidDataException();
                File.Delete(file);
            }

            public void Archive(byte[] expected, Action recheck)
            {
                // Same-directory rename retains the DPAPI blob and its original
                // protection context. Never overwrite an earlier archive.
                string archive = Path.Combine(root, "proxy-lease-v1.archived-" + Guid.NewGuid().ToString("N") + ".dpapi");
                if (!SameBlob(Read(), expected)) throw new InvalidDataException();
                recheck();
                if (!SameBlob(Read(), expected)) throw new InvalidDataException();
                File.Move(file, archive);
            }

            public void ReplaceAndArchive(byte[] expected, byte[] replacement, Action recheck)
            {
                // The same-directory replace preserves the old ciphertext as
                // the backup and never publishes an incomplete recovery file.
                if (!SameBlob(Read(), expected) || SameBlob(expected, replacement)) throw new InvalidDataException();
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                string archive = Path.Combine(root, "proxy-lease-v1.archived-" + Guid.NewGuid().ToString("N") + ".dpapi");
                bool staged = false;
                try {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 4096, FileOptions.WriteThrough)) {
                        staged = true;
                        stream.Write(replacement, 0, replacement.Length);
                        stream.Flush(true);
                    }
                    recheck();
                    if (File.Exists(archive) || !SameBlob(ReadLocal(temporary), replacement))
                        throw new InvalidDataException();
                    try {
                        // Deny in-place writers through the final comparison
                        // while still allowing ReplaceFile to rename the file.
                        Local(root);
                        Local(file);
                        using (var guard = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) {
                            if (!SameBlob(Read(), expected)) throw new InvalidDataException();
                            File.Replace(temporary, file, archive);
                            staged = false;
                        }
                    } catch {
                        // A failed ReplaceFile can already have renamed the
                        // original to the backup. Never overwrite a new file.
                        if (Read() == null && SameBlob(ReadLocal(archive), expected)) File.Move(archive, file);
                        throw;
                    }
                    if (!SameBlob(ReadLocal(archive), expected) || !SameBlob(Read(), replacement))
                        throw new InvalidDataException();
                } finally { if (staged) File.Delete(temporary); }
            }
        }

        private sealed class WindowsHost : IHost
        {
            private const string Internet = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
            private const string InternetPolicy = @"Software\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";
            private const string IePolicy = @"Software\Policies\Microsoft\Internet Explorer\Control Panel";
            private static readonly IntPtr Hkcu = new IntPtr(unchecked((int)0x80000001));
            private const int KeyQuery = 1, KeySet = 2, NotFound = 2;
            private const int PerConnection = 75, ChangedOption = 39, ProxyChanged = 95, Refresh = 37;

            private static bool HasPolicy(RegistryKey hive, string path, params string[] names)
            {
                using (var key = hive.OpenSubKey(path, false)) {
                    if (key == null) return false;
                    return key.GetValueNames().Any(n => names.Contains(n, StringComparer.OrdinalIgnoreCase));
                }
            }

            private static bool Managed()
            {
                foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine }) {
                    if (HasPolicy(hive, IePolicy, "Proxy", "Autoconfig", "ConnectionsTab") ||
                        HasPolicy(hive, InternetPolicy, "ProxySettingsPerUser", "ProxyEnable", "ProxyServer",
                            "ProxyOverride", "AutoConfigURL", "AutoDetect", "EnableAutoProxyResultCache") ||
                        HasPolicy(hive, InternetPolicy + @"\Connections", "DefaultConnectionSettings", "SavedLegacySettings") ||
                        HasPolicy(hive, InternetPolicy.Replace("Internet Settings", "InternetSettings"), "ProxySettingsPerUser"))
                        return true;
                }
                const string mdm = @"Software\Microsoft\PolicyManager\current\device\NetworkProxy";
                return HasPolicy(Registry.LocalMachine, mdm, "ProxySettingsPerUser", "ProxyServer", "AutoDetect", "SetupScriptUrl") ||
                    HasPolicy(Registry.LocalMachine, mdm + @"\ProxyServer", "ProxyAddress", "Exceptions", "UseProxyForLocalAddresses");
            }

            private static Raw[] Snapshot(SafeRegistryHandle key)
            {
                var values = new Raw[Names.Length];
                for (int i = 0; i < values.Length; ++i) {
                    int kind, count = 0;
                    int result = RegQueryValueExW(key, Names[i], IntPtr.Zero, out kind, null, ref count);
                    if (result == NotFound) continue;
                    if (result != 0 || count < 0 || count > FieldLimit) throw new IOException();
                    int type;
                    var bytes = new byte[count];
                    if (RegQueryValueExW(key, Names[i], IntPtr.Zero, out type, bytes, ref count) != 0 ||
                        count != bytes.Length || type != kind) throw new IOException();
                    values[i] = new Raw(type, bytes);
                }
                return values;
            }

            public State Read()
            {
                var state = new State { Managed = Managed() };
                if (state.Managed) return state;
                SafeRegistryHandle key;
                if (RegOpenKeyExW(Hkcu, Internet, 0, KeyQuery, out key) != 0) throw new IOException();
                using (key) state.Values = Snapshot(key);
                ReadWinInet(state);
                return state;
            }

            public void Exchange(Raw[] expected, Raw[] replacement)
            {
                if (Managed()) throw new Rejected(Blocked);
                // A normal read followed by SetValue can clobber a concurrent
                // edit, or leave a half-written proxy on process termination.
                // Fail closed if the host cannot transact registry values.
                using (var transaction = CreateTransaction(IntPtr.Zero, IntPtr.Zero, 0, 0, 0, 5000, null)) {
                    if (transaction.IsInvalid) throw new IOException();
                    SafeRegistryHandle key;
                    if (RegOpenKeyTransactedW(Hkcu, Internet, 0, KeyQuery | KeySet, out key, transaction, IntPtr.Zero) != 0)
                        throw new IOException();
                    using (key) {
                        if (!Equal(Snapshot(key), expected)) throw new Rejected(Changed);
                        foreach (var index in new[] { Server, Enable }) {
                            var field = replacement[index];
                            if (Raw.Same(field, expected[index])) continue;
                            int status = field == null ? RegDeleteValueW(key, Names[index]) :
                                RegSetValueExW(key, Names[index], 0, field.Kind, field.Bytes, field.Bytes.Length);
                            if (status != 0) throw new IOException();
                        }
                        if (!Equal(Snapshot(key), replacement) || Managed()) throw new Rejected(Changed);
                    }
                    if (!CommitTransaction(transaction)) throw new IOException();
                    // Closing an uncommitted KTM handle rolls back all changes.
                }
            }

            public void Notify()
            {
                bool ok = InternetSetOptionW(IntPtr.Zero, ChangedOption, IntPtr.Zero, 0);
                ok &= InternetSetOptionW(IntPtr.Zero, ProxyChanged, IntPtr.Zero, 0);
                ok &= InternetSetOptionW(IntPtr.Zero, Refresh, IntPtr.Zero, 0);
                if (!ok) throw new IOException();
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct OptionList
            {
                internal int Size;
                internal IntPtr Connection;
                internal int Count, Error;
                internal IntPtr Options;
            }

            internal static void ReadWinInet(State state)
            {
                // Default LAN connection only. INTERNET_PER_CONN_OPTION uses a
                // DWORD discriminator followed by a union (DWORD, pointer, FILETIME).
                // A saved URL can be returned for a disabled PAC. Query both
                // activation masks instead of loading the dormant script address.
                // Snapshot() continues to guard an actual HKCU AutoConfigURL.
                int[] names = { 10, 1, 2 }; // FLAGS_UI, FLAGS, PROXY_SERVER
                int offset = IntPtr.Size, stride = offset + 8;
                int size = Marshal.SizeOf(typeof(OptionList));
                IntPtr buffer = Marshal.AllocHGlobal(stride * names.Length);
                try {
                    for (int i = 0; i < names.Length; ++i) {
                        Marshal.WriteInt32(buffer, stride * i, names[i]);
                        Marshal.WriteInt64(buffer, stride * i + offset, 0L);
                    }
                    var list = new OptionList { Size = size, Connection = IntPtr.Zero, Count = names.Length, Error = 0, Options = buffer };
                    if (!InternetQueryOptionW(IntPtr.Zero, PerConnection, ref list, ref size)) throw new IOException();
                    state.UiFlags = Marshal.ReadInt32(buffer, offset);
                    state.Flags = Marshal.ReadInt32(buffer, stride + offset);
                    state.EffectiveServer = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 2 * stride + offset)) ?? "";
                    state.HasScript = ScriptActive(state.Flags,state.UiFlags);
                } finally {
                    for (int i = 2; i < names.Length; ++i) {
                        IntPtr text = Marshal.ReadIntPtr(buffer, stride * i + offset);
                        if (text != IntPtr.Zero) GlobalFree(text);
                    }
                    Marshal.FreeHGlobal(buffer);
                }
            }

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int RegOpenKeyExW(IntPtr hive, string name, int options, int access, out SafeRegistryHandle key);
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int RegOpenKeyTransactedW(IntPtr hive, string name, int options, int access,
                out SafeRegistryHandle key, SafeFileHandle transaction, IntPtr extended);
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int RegQueryValueExW(SafeRegistryHandle key, string name, IntPtr reserved,
                out int type, [Out] byte[] bytes, ref int length);
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int RegSetValueExW(SafeRegistryHandle key, string name, int reserved,
                int type, byte[] bytes, int length);
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int RegDeleteValueW(SafeRegistryHandle key, string name);
            [DllImport("KtmW32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern SafeFileHandle CreateTransaction(IntPtr attrs, IntPtr id, int options,
                int level, int flags, int timeout, string description);
            [DllImport("KtmW32.dll", ExactSpelling = true)]
            private static extern bool CommitTransaction(SafeFileHandle transaction);
            [DllImport("wininet.dll", ExactSpelling = true)]
            private static extern bool InternetQueryOptionW(IntPtr handle, int option, ref OptionList list, ref int length);
            [DllImport("wininet.dll", ExactSpelling = true)]
            private static extern bool InternetSetOptionW(IntPtr handle, int option, IntPtr data, int size);
            [DllImport("kernel32.dll", ExactSpelling = true)]
            private static extern IntPtr GlobalFree(IntPtr handle);
        }
    }
}
