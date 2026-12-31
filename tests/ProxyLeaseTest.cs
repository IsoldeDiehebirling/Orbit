// Standalone offline regression suite: compile with src/ProxyLease.cs and
// /r:System.Security.dll. The default suite uses only the two doubles below.
// LEASE_FILE_QA additionally checks replacement using synthetic bytes in a
// private test directory. Neither mode touches Windows settings or real leases.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Raw = Orbit.ProxyLease.Raw;
using State = Orbit.ProxyLease.State;

namespace Orbit
{
    internal static class ProxyLeaseTest
    {
        private const string Secret = "test-secret-do-not-report";
        private const string OwnedServer = "http=127.0.0.1:17893;https=127.0.0.1:17893";
        private static int checks;

        private static void Check(bool valid, string label)
        {
            if (!valid) throw new Exception("FAIL " + label);
            ++checks;
        }

        private static void Reject(Action operation, string label)
        {
            try { operation(); }
            catch (InvalidOperationException problem) {
                Check(problem.InnerException == null && !problem.Message.Contains(Secret) &&
                    !problem.Message.Contains("127.0.0.1") && problem.Message.Any(c => c >= 0x4e00 && c <= 0x9fff),
                    label + " sanitized");
                return;
            }
            throw new Exception("Expected rejection: " + label);
        }

        private sealed class Token : IDisposable
        {
            private Action release;
            internal Token(Action release) { this.release = release; }
            public void Dispose() { var action = release; release = null; if (action != null) action(); }
        }

        // An opaque in-memory ticket simulates the user-bound protection
        // provider. Unknown tickets fail before the backup codec sees plaintext.
        internal sealed class Vault : ProxyLease.IVault, ProxyLease.IRetirementVault
        {
            public byte[] Stored;
            public volatile bool Held;
            public bool FailSeal, FailOpen, FailCreate, FailRemove, FailRead, CorruptCreate;
            public int Created, Removed, WritableLocks;
            public bool FailArchive;
            public Action BeforeArchive;
            public Action BeforeReplace, AfterReplace;
            public readonly List<byte[]> Archived = new List<byte[]>();
            private readonly Dictionary<int,byte[]> records = new Dictionary<int,byte[]>();
            public IDisposable Lock(bool create)
            {
                if (Held) throw new IOException(Secret);
                if (create) ++WritableLocks;
                Held = true;
                return new Token(() => Held = false);
            }
            public byte[] Read()
            {
                if (FailRead) throw new IOException(Secret);
                return Stored == null ? null : (byte[])Stored.Clone();
            }
            public void Create(byte[] value)
            {
                if (FailCreate || Stored != null || !Held) throw new IOException(Secret);
                Stored = (byte[])value.Clone();
                if (CorruptCreate) Stored[0] ^= 32;
                ++Created;
            }
            public void Remove(byte[] expected)
            {
                if (FailRemove || !Held || Stored == null || !expected.SequenceEqual(Stored)) throw new IOException(Secret);
                Stored = null;
                ++Removed;
            }
            public void Archive(byte[] expected, Action recheck)
            {
                if (!Held || Stored == null || !expected.SequenceEqual(Stored)) throw new IOException(Secret);
                var race = BeforeArchive;
                BeforeArchive = null;
                if (race != null) race();
                recheck();
                if (FailArchive || Stored == null || !expected.SequenceEqual(Stored)) throw new IOException(Secret);
                Archived.Add(Stored);
                Stored = null;
            }
            public void ReplaceAndArchive(byte[] expected, byte[] replacement, Action recheck)
            {
                if (!Held || Stored == null || !expected.SequenceEqual(Stored)) throw new IOException(Secret);
                if (BeforeReplace != null) BeforeReplace();
                recheck();
                if (FailArchive || !Held || Stored == null || !expected.SequenceEqual(Stored)) throw new IOException(Secret);
                Archived.Add(Stored);
                Stored = (byte[])replacement.Clone();
                if (AfterReplace != null) AfterReplace();
            }
            public byte[] Seal(byte[] data)
            {
                if (FailSeal) throw new IOException(Secret);
                int id = records.Count + 1;
                records.Add(id, (byte[])data.Clone());
                return BitConverter.GetBytes(id);
            }
            public byte[] Open(byte[] data)
            {
                byte[] plain;
                if (FailOpen || data == null || data.Length != 4 || !records.TryGetValue(BitConverter.ToInt32(data, 0), out plain))
                    throw new InvalidDataException(Secret);
                return (byte[])plain.Clone();
            }
            public void Crash() { Held = false; }
        }

        internal sealed class Host : ProxyLease.IHost
        {
            public Vault Records = new Vault();
            public Raw[] Values = new Raw[5];
            public int Flags = 1, UiFlags = 1;
            public string Effective = "";
            public bool Managed, HasScript, FailRead, FailExchange;
            public int Writes, Notices, FailedNotices;
            public Action BeforeExchange, AfterExchange;
            public bool SavedBeforeWrite = true;
            public long Clock = 500000;
            public ProxyLease Lease() { return new ProxyLease(this, Records, () => Clock); }
            public State Read()
            {
                if (FailRead) throw new UnauthorizedAccessException(Secret);
                return new State { Values = Clone(Values), Flags = Flags, UiFlags = UiFlags,
                    Managed = Managed, HasScript = HasScript, EffectiveServer = Effective };
            }
            public static Raw[] Clone(Raw[] entries)
            {
                return entries.Select(v => v == null ? null : new Raw(v.Kind, (byte[])v.Bytes.Clone())).ToArray();
            }
            public void Reset(Raw[] state) { Values = Clone(state); Adopt(); }
            public void Adopt()
            {
                UiFlags = Flags = Raw.Flag(Values[0]) == 1 ? 3 : 1;
                Effective = Flags == 3 ? Raw.StringOf(Values[1]) : "";
            }
            public void Exchange(Raw[] expected, Raw[] replacement)
            {
                var before = BeforeExchange;
                BeforeExchange = null;
                if (before != null) before();
                if (FailExchange || Managed || !ProxyLease.Equal(Values, expected)) throw new IOException(Secret);
                if (!Records.Held || Records.Stored == null) SavedBeforeWrite = false;
                var actual = Clone(Values);
                actual[0] = replacement[0];
                actual[1] = replacement[1];
                if (!ProxyLease.Equal(actual, replacement)) throw new Exception("unexpected extra write");
                Values = Clone(actual);
                ++Writes;
                var after = AfterExchange;
                AfterExchange = null;
                if (after != null) after();
            }
            public void Notify()
            {
                ++Notices;
                if (FailedNotices > 0) { --FailedNotices; throw new IOException(Secret); }
                Adopt();
            }
        }

        private static Raw Expand(string value)
        {
            return new Raw(2, Encoding.Unicode.GetBytes(value + "\0"));
        }

        private static Raw[] Existing()
        {
            return new[] { Raw.Dword(1), Expand("http=proxy.example:8081;https=other.example:8082"),
                Expand("<local>;*.测试;%BYPASS%;" + Secret), Raw.Text(""), Raw.Dword(0) };
        }

        private static void RetainedTrial()
        {
            const int port=17893;
            var original=Existing();
            foreach(string scenario in new[]{"clean","port","flags","flagdiff","pac","policy","read","vaultread",
                "vaultswap","bypass","scope","effective","restore","same-port","retire","old-retirement"}){
                var h=new Host();
                h.Reset(original);
                if(scenario=="retire"||scenario=="old-retirement"){
                    h.Values[1]=Raw.Text("127.0.0.1:7897");
                    h.Adopt();
                }
                var owner=h.Lease();
                Check(owner.PreserveForTun(port)==null,"external lease rejected");
                owner.Acquire(port);
                if(scenario=="old-retirement")owner.RetireLocal(owner.LocalExitTicket(),true);
                var proof=owner.PreserveForTun(port);
                Check(proof!=null&&proof()&&proof(),"active lease can be rechecked "+scenario);
                Check(owner.PreserveForTun(port+1)==null&&h.Lease().PreserveForTun(port)==null,
                    "another port or instance cannot borrow the proof");
                if(scenario=="port")h.Values[1]=Raw.Text("127.0.0.1:7897");
                if(scenario=="flags")h.Flags=h.UiFlags=2;
                if(scenario=="flagdiff")h.UiFlags=2;
                if(scenario=="pac")h.HasScript=true;
                if(scenario=="policy")h.Managed=true;
                if(scenario=="read")h.FailRead=true;
                if(scenario=="vaultread")h.Records.FailRead=true;
                if(scenario=="vaultswap")h.Records.Stored=new byte[4];
                if(scenario=="bypass")h.Values[2]=Raw.Text("other");
                if(scenario=="scope")h.Values[4]=Raw.Dword(1);
                if(scenario=="effective")h.Effective="127.0.0.1:9001";
                if(scenario=="restore"||scenario=="same-port")owner.Restore();
                if(scenario=="same-port")owner.Acquire(port);
                if(scenario=="retire")owner.RetireLocal(owner.LocalExitTicket(),true);
                int writes=h.Writes,notices=h.Notices,creates=h.Records.Created,removed=h.Records.Removed;
                var current=Host.Clone(h.Values);
                var stored=h.Records.Stored;
                bool expected=scenario=="clean"||scenario=="old-retirement";
                Check(proof()==expected,"retained proxy identity "+scenario);
                h.FailRead=h.Records.FailRead=false;
                if(scenario=="flags"||scenario=="flagdiff")h.Adopt();
                Check(proof()==expected,"old proof remains invalid "+scenario);
                Check(h.Writes==writes&&h.Notices==notices&&creates==h.Records.Created&&removed==h.Records.Removed&&
                    stored==h.Records.Stored&&ProxyLease.Equal(h.Values,current),"read only "+scenario);
                if(expected){
                    Check(h.Records.Held&&owner.Owned&&owner.LocalRetired==(scenario=="old-retirement"),
                        "exit policy preserved");
                    owner.Restore();
                    Check(!proof()&&h.Writes==writes+1&&h.Notices==notices+1,"normal exit remains available");
                }
            }
        }

        private static void LoginAcquisition()
        {
            var host=new Host();
            var before=new[]{Raw.Dword(0),Raw.Text("127.0.0.1:7897"),Raw.Text("<local>"),null,Raw.Dword(0)};
            host.Reset(before);
            var lease=host.Lease();
            lease.AcquireIfOff(17893);
            Check(lease.Owned&&host.Writes==1&&host.SavedBeforeWrite,"login records inactive proxy and acquires once");
            Reject(()=>lease.AcquireIfOff(17893),"no repeated login grant");
            lease.Restore();
            Check(ProxyLease.Equal(before,host.Values)&&host.Records.Stored==null,"login restores prior disabled proxy and bypass");

            foreach(var blocked in new[]{new Host(),new Host{HasScript=true},new Host{Managed=true},
                new Host{UiFlags=9},new Host{Flags=5}}){
                if(!blocked.Managed&&!blocked.HasScript&&blocked.UiFlags==1&&blocked.Flags==1)blocked.Reset(Existing());
                var original=Host.Clone(blocked.Values);
                Reject(()=>blocked.Lease().AcquireIfOff(17893),"login cannot displace automatic, managed or active proxy");
                Check(blocked.Writes==0&&blocked.Records.Created==0&&ProxyLease.Equal(blocked.Values,original),
                    "login refusal has no mutation");
            }
            var changed=new Host();
            var deferred=changed.Lease();
            Check(deferred.Status=="off","login observes disabled proxy initially");
            changed.Reset(Existing());
            Reject(()=>deferred.AcquireIfOff(17893),"external proxy enabled after inspection");
            Check(changed.Records.Created==0&&changed.Writes==0,"transaction rechecks actual snapshot before backup");
            var race=new Host();
            race.BeforeExchange=()=>race.Reset(Existing());
            Reject(()=>race.Lease().AcquireIfOff(17893),"proxy changed between backup and exchange");
            Check(race.Writes==0&&race.Records.Stored==null&&ProxyLease.Equal(race.Values,Existing()),"exchange does not displace new proxy");
            var pending=new Host();
            pending.Lease().Acquire(17893);
            pending.Records.Crash();
            var saved=Host.Clone(pending.Values);
            Reject(()=>pending.Lease().AcquireIfOff(17894),"login does not recover crashed lease");
            Check(pending.Writes==1&&pending.Records.Created==1&&ProxyLease.Equal(saved,pending.Values),"crash backup remains intact");
        }

        private static void RoundTrips()
        {
            foreach (var before in new[] {
                new Raw[5],
                new[] { Raw.Dword(0), Raw.Text(""), Raw.Text(""), null, null },
                new[] { Raw.Dword(0), Expand("%ORIGINAL%:1000"), null, Expand(""), Raw.Dword(0) },
                new[] { Raw.Dword(1), Raw.Text("proxy.example:8080"), Raw.Text("<local>"), null, null },
                Existing()
            }) {
                var system = new Host();
                system.Reset(before);
                var lease = system.Lease();
                string initial = Raw.Flag(before[0]) == 1 ? "external" : "off";
                Check(lease.Status == initial && !lease.Owned && system.Records.Created == 0, "initial status has no side effects");
                lease.Restore();
                Check(system.Writes == 0 && system.Notices == 0, "exit never alters an external proxy");
                lease.Acquire(17893);
                Check(lease.Status == "owned" && lease.Owned && system.Records.Held, "verified live ownership");
                Check(system.SavedBeforeWrite && system.Records.Created == 1 && system.Writes == 1 && system.Notices == 1,
                    "one committed write with prior protected backup");
                Check(Raw.Flag(system.Values[0]) == 1 && system.Values[1].Kind == 1 &&
                    Raw.StringOf(system.Values[1]) == OwnedServer, "HTTP+HTTPS bound to loopback only");
                Check(Enumerable.Range(2,3).All(i => Raw.Same(before[i],system.Values[i])),
                    "bypass, configuration and detection remain untouched");
                Check(!Encoding.Unicode.GetString(system.Records.Stored).Contains(Secret), "opaque store sees no plaintext");
                lease.Acquire(17893);
                Reject(() => lease.Acquire(17894), "second port");
                Reject(lease.Recover, "recovery unavailable while owned");
                Check(system.Writes == 1 && system.Records.Created == 1, "idempotent acquire preserves first backup");
                lease.Restore();
                lease.Restore();
                Check(lease.Status == initial && !lease.Owned && ProxyLease.Equal(before,system.Values), "byte-exact restoration");
                Check(system.Writes == 2 && system.Notices == 2 && system.Records.Removed == 1 &&
                    system.Records.Stored == null && !system.Records.Held, "verified cleanup once");
            }
            var duplicate = new Host();
            duplicate.Reset(new[] { Raw.Dword(1), Raw.Text(OwnedServer), null, null, null });
            Reject(() => duplicate.Lease().Acquire(17893), "already enabled by user");
            Check(duplicate.Writes == 0 && duplicate.Records.Created == 0, "no inherited ownership of identical state");

            var parallel = new Host();
            var first = parallel.Lease();
            Parallel.For(0, 50, i => first.Acquire(17893));
            Check(first.Owned && parallel.Writes == 1, "serialized duplicate acquire");
            Parallel.For(0, 50, i => first.Restore());
            Check(!first.Owned && parallel.Writes == 2, "serialized duplicate restore");
        }

        private static void Unsupported()
        {
            foreach (int port in new[] { Int32.MinValue, -1, 0, 65536, Int32.MaxValue }) {
                var system = new Host();
                Reject(() => system.Lease().Acquire(port), "invalid port");
                Check(system.Writes == 0 && system.Records.Created == 0, "invalid port has no effect");
            }
            foreach (var setup in new Action<Host>[] {
                h => h.Managed = true,
                h => h.HasScript = true,
                h => h.Values[3] = Raw.Text("http://config.example/" + Secret),
                h => h.Values[4] = Raw.Dword(1),
                h => h.UiFlags = 5,
                h => h.Flags = 7,
                h => h.UiFlags = 9,
                h => h.Flags = 5,
                h => h.Flags = 0,
                h => h.Flags = 17,
                h => h.Flags = 3,
                h => h.Values[0] = Raw.Text("1"),
                h => h.Values[0] = Raw.Dword(2),
                h => h.Values[0] = Raw.Dword(1),
                h => h.Values[1] = new Raw(3,new byte[] { 1, 2 }),
                h => h.Values[2] = new Raw(1,new byte[] { 1 }),
                h => h.Values[3] = new Raw(1,new byte[] { 1, 2 }),
                h => h.Values[4] = new Raw(4,new byte[] { 0 }),
                h => h.Values[1] = Raw.Text("a\0b"),
                h => h.Values[1] = Raw.Text(new string('a', 65536)),
                h => h.Reset(new[] { Raw.Dword(1), Raw.Text("socks=proxy.example:80"), null, null, null }),
                h => h.Reset(new[] { Raw.Dword(1), Raw.Text("http=a:1;http=b:2"), null, null, null }),
                h => { h.Reset(Existing()); h.Effective = "another:1234"; },
                h => h.FailRead = true
            }) {
                var system = new Host();
                setup(system);
                var lease = system.Lease();
                Check(lease.Status == "unsupported" && !lease.Owned, "unsafe settings rejected on inspection");
                Reject(() => lease.Acquire(17893), "unsafe settings");
                Check(system.Writes == 0 && system.Notices == 0 && system.Records.Created == 0 && !system.Records.Held,
                    "unsupported state did not write");
            }
            var low = new Host();
            var boundary = low.Lease();
            foreach (int port in new[] { 1, 65535 }) {
                boundary.Acquire(port);
                Check(boundary.Owned && Raw.StringOf(low.Values[1]).EndsWith(":" + port, StringComparison.Ordinal), "port boundary");
                boundary.Restore();
            }
        }

        private static void Drift()
        {
            foreach (var setup in new Action<Host>[] {
                h => { h.Values[1] = Raw.Text("other.example:3128"); h.Adopt(); },
                h => { h.Values[0] = Raw.Dword(0); h.Adopt(); },
                h => h.Values[2] = Raw.Text("*.external"),
                h => h.Values[1] = Expand(OwnedServer),
                h => h.Values[3] = Raw.Text("https://example.invalid/wpad.dat"),
                h => h.Values[4] = Raw.Dword(1),
                h => h.Managed = true,
                h => h.UiFlags = 11,
                h => h.Effective = "other.example:1111"
            }) {
                var system = new Host();
                system.Reset(Existing());
                var lease = system.Lease();
                lease.Acquire(17893);
                setup(system);
                var external = Host.Clone(system.Values);
                Check(lease.Status == "conflict" && !lease.Owned, "external change ends ownership");
                Reject(lease.Restore, "avoid overwriting external state");
                Reject(lease.Recover, "no forced recovery on drift");
                Check(system.Writes == 1 && ProxyLease.Equal(external,system.Values) && system.Records.Stored != null,
                    "preserve external state and protected record");
            }
            var unseen = new Host();
            var active = unseen.Lease();
            active.Acquire(17893);
            unseen.Values[2] = Raw.Text("new-bypass");
            Reject(active.Restore, "direct restore rechecks even without Status");
            Check(unseen.Writes == 1 && "new-bypass" == Raw.StringOf(unseen.Values[2]), "restore caught unseen edit");
            var runtime = new Host();
            var changed = runtime.Lease();
            changed.Acquire(17893);
            runtime.Flags = runtime.UiFlags = 1;
            Reject(changed.Restore, "live proxy was disabled independently of registry writes");
            Check(runtime.Writes == 1 && runtime.Notices == 1 && !changed.Owned,
                "normal restore cannot reuse crash-only permission to repair mismatched runtime state");
            var restored = new Host();
            var off = restored.Lease();
            off.Acquire(17893);
            restored.Reset(new Raw[5]);
            Reject(off.Restore, "external program already restored original state");
            Check(restored.Writes == 1 && restored.Notices == 1 && off.Status == "recoverable",
                "already restored values are not written or notified on exit");
            off.Recover();
            Check(restored.Writes == 1 && off.Status == "off", "explicit cleanup remains possible");

            var race = new Host();
            race.BeforeExchange = () => race.Values[1] = Raw.Text("raced");
            Reject(() => race.Lease().Acquire(17893), "edit inside acquisition");
            Check(race.Writes == 0 && race.Records.Stored == null && Raw.StringOf(race.Values[1]) == "raced",
                "atomic acquisition compare");
            race = new Host();
            var done = race.Lease();
            done.Acquire(17893);
            race.BeforeExchange = () => race.Values[1] = Raw.Text("raced");
            Reject(done.Restore, "edit inside restoration");
            Check(race.Writes == 1 && done.Status == "conflict" && Raw.StringOf(race.Values[1]) == "raced",
                "atomic restoration compare");
            race = new Host();
            race.AfterExchange = () => race.Values[1] = Raw.Text("new-application");
            Reject(() => race.Lease().Acquire(17893), "edit just after transaction");
            Check(race.Writes == 1 && Raw.StringOf(race.Values[1]) == "new-application" && race.Lease().Status == "conflict",
                "rollback never overwrites a later third-party edit");
        }

        private static void Interrupted()
        {
            foreach (int stage in new[] { 0, 1, 2, 3 }) {
                var system = new Host();
                var original = Existing();
                system.Reset(original);
                var first = system.Lease();
                first.Acquire(17893);
                var second = system.Lease();
                Check(second.Status == "conflict" && !second.Owned, "live owner is exclusive");
                Reject(second.Recover, "another live owner");
                Reject(() => second.Acquire(8080), "second owner refused");
                system.Records.Crash();
                if (stage == 0) system.Reset(original); // pre-commit
                if (stage == 1) system.Effective = Raw.StringOf(original[1]); // before notify
                if (stage == 3) system.Values = Host.Clone(original); // restore committed, not yet notified
                Check(second.Status == "recoverable" && !second.Owned, "interrupted lease detected");
                second.Restore();
                Check(system.Writes == 1 && system.Records.Stored != null, "startup and exit never implicitly recover");
                Reject(() => second.Acquire(8080), "new session cannot overwrite a pending record");
                second.Recover();
                Check(ProxyLease.Equal(original,system.Values) && second.Status == "external" && system.Records.Stored == null,
                    "explicit crash recovery restores or completes a previous restore");
                Check(system.Writes == (stage == 0 || stage == 3 ? 1 : 2), "no duplicate writes after interruption");
            }
        }

        private static void Failures()
        {
            foreach (var setup in new Action<Host>[] {
                h => h.Records.FailRead = true, h => h.Records.FailSeal = true, h => h.Records.FailOpen = true,
                h => h.Records.FailCreate = true, h => h.Records.CorruptCreate = true, h => h.FailExchange = true
            }) {
                var system = new Host();
                setup(system);
                Reject(() => system.Lease().Acquire(17893), "failed acquisition");
                Check(system.Writes == 0 && system.Notices == 0 && !system.Records.Held, "no write without verified backup");
            }
            var rollback = new Host { FailedNotices = 1 };
            var attempt = rollback.Lease();
            Reject(() => attempt.Acquire(17893), "notification failed");
            Check(attempt.Status == "off" && rollback.Writes == 2 && rollback.Notices == 2 && rollback.Records.Stored == null,
                "failed notification rolled back and re-notified");
            var deferred = new Host { FailedNotices = 2 };
            var interrupted = deferred.Lease();
            Reject(() => interrupted.Acquire(17893), "rollback notification failed");
            Check(interrupted.Status == "recoverable" && deferred.Writes == 2 && deferred.Records.Stored != null,
                "preserve record if notification still fails");
            interrupted.Recover();
            Check(interrupted.Status == "off" && deferred.Writes == 2, "retry notification only");
            var retry = new Host();
            var managed = retry.Lease();
            managed.Acquire(17893);
            retry.FailExchange = true;
            Reject(managed.Restore, "transaction unavailable");
            Check(managed.Owned && retry.Records.Stored != null, "still owned on failed restore transaction");
            retry.FailExchange = false;
            retry.Records.FailRemove = true;
            Reject(managed.Restore, "backup cleanup interrupted");
            Check(!managed.Owned && managed.Status == "recoverable" && retry.Records.Stored != null, "recoverable cleanup");
            retry.Records.FailRemove = false;
            managed.Recover();
            Check(retry.Writes == 2 && retry.Records.Stored == null && managed.Status == "off", "cleanup without rewrite");
            Reject(managed.Recover, "nothing left to restore");
        }

        private static void Corruption()
        {
            foreach (var corrupt in new Action<Vault>[] {
                v => v.Stored[0] ^= 64,
                v => v.FailOpen = true,
                v => v.Stored = new byte[0],
                v => v.Stored = new byte[400000],
                v => { var bytes = v.Open(v.Stored); bytes[0] ^= 8; v.Stored = v.Seal(bytes); },
                v => { var bytes = v.Open(v.Stored); Array.Clear(bytes,4,4); v.Stored = v.Seal(bytes); },
                v => { var bytes = v.Open(v.Stored); bytes[8] = 99; v.Stored = v.Seal(bytes); },
                v => { var bytes = v.Open(v.Stored); bytes[15] = 124; v.Stored = v.Seal(bytes); },
                v => v.Stored = v.Seal(v.Open(v.Stored).Take(6).ToArray()),
                v => v.Stored = v.Seal(v.Open(v.Stored).Concat(new byte[]{23}).ToArray())
            }) {
                var system = new Host();
                system.Reset(Existing());
                system.Lease().Acquire(17893);
                system.Records.Crash();
                corrupt(system.Records);
                var next = system.Lease();
                Check(next.Status == "conflict" && !next.Owned, "corrupt or unreadable record");
                Reject(next.Recover, "refuse damaged record");
                Reject(() => next.Acquire(1234), "refuse to overwrite damaged record");
                Check(system.Writes == 1 && system.Records.Stored != null, "damaged recovery never writes");
                system.Reset(new[] { Raw.Dword(1), Raw.Text("localhost:3128"), null, null, null });
                Check(next.ArchiveTicket() == "", "corrupt or unreadable record cannot be archived");
            }
        }

        private static ProxyLease ChangedHost(Host system)
        {
            system.Reset(Existing());
            var lease = system.Lease();
            lease.Acquire(17893);
            system.Values[1] = Raw.Text("127.0.0.1:7897");
            system.Adopt();
            Check(lease.Status == "conflict" && !system.Records.Held, "third-party change ends ownership");
            return lease;
        }

        private static void ArchiveSuccess()
        {
            foreach (var current in new[] {
                new Raw[5],
                new[] {Raw.Dword(0),Raw.Text(""),null,null,null},
                new[] {Raw.Dword(0),Raw.Text("127.0.0.1:7897"),null,null,null},
                new[] {Raw.Dword(1),Raw.Text("127.0.0.1:7897"),null,null,null},
                new[] {Raw.Dword(1),Expand("http=other.example:6123;https=other.example:7777"),Raw.Text(Secret),null,null},
                new[] {Raw.Dword(1),Raw.Text(" HTTP = [::1]:7897 ; hTtPs = localhost:7898;"),null,null,null},
                new[] {Raw.Dword(1),Raw.Text("http=127.0.0.1:1;https=localhost:65535;ftp=host:21;socks=[::1]:1080"),null,null,null}
            }) {
                var system = new Host();
                var lease = ChangedHost(system);
                system.Reset(current);
                var vault = system.Records;
                byte[] stale = vault.Read();
                int locks = vault.WritableLocks;
                bool manualOff;
                string ticket = lease.ArchiveTicket(out manualOff);
                Check(manualOff == (Raw.Flag(current[0]) == 0), "archive prompt agrees with active manual switch");
                Guid opaque;
                Check(Guid.TryParseExact(ticket, "N", out opaque) && !ticket.Contains(Secret) &&
                    lease.Status == "conflict" && ticket == lease.ArchiveTicket(), "stable opaque confirmation ticket");
                Check(vault.WritableLocks == locks && !vault.Held && vault.Archived.Count == 0 &&
                    stale.SequenceEqual(vault.Read()) && system.Writes == 1 && system.Notices == 1,
                    "inspection creates no file and never exchanges or notifies");
                lease.Archive(ticket, true);
                Check(vault.Archived.Count == 1 && stale.SequenceEqual(vault.Archived[0]) &&
                    vault.Stored == null && !vault.Held && vault.Removed == 0 && vault.Created == 1,
                    "only original sealed bytes moved, no deletion or replacement");
                Check(ProxyLease.Equal(current,system.Values) && system.Writes == 1 && system.Notices == 1 &&
                    lease.Status != "conflict" && !lease.Owned && lease.ArchiveTicket() == "",
                    "third party settings unchanged and stale conflict cleared");
                Reject(() => lease.Archive(ticket,true),"ticket cannot be reused");
                lease.Restore();
                Check(system.Writes == 1 && system.Notices == 1,"exit after archive never touches proxy");
                if (lease.Status == "external" || lease.Status == "off") {
                    lease.Acquire(17893);
                    lease.Restore();
                    Check(ProxyLease.Equal(current,system.Values) && stale.SequenceEqual(vault.Archived.Single()),
                        "subsequent explicit lease restores latest external state, keeping archive");
                }
            }
            var restarted = new Host();
            restarted.Reset(Existing());
            var first = restarted.Lease();
            first.Acquire(17893);
            Check(first.ArchiveTicket() == "" && first.Owned, "cannot archive a live lease");
            restarted.Values[1] = Raw.Text("other.example:3210");
            restarted.Adopt();
            var next = restarted.Lease();
            Check(next.ArchiveTicket() == "" && restarted.Records.Held, "another live owner holds lock");
            restarted.Records.Crash();
            Check(next.Status == "conflict", "detect stale lease after restart");
            string saved = next.ArchiveTicket();
            int applied = 0;
            Parallel.For(0, 20, i => {
                try { next.Archive(saved,true); System.Threading.Interlocked.Increment(ref applied); }
                catch (InvalidOperationException) { }
            });
            Check(applied == 1 && restarted.Records.Archived.Count == 1 && restarted.Writes == 1 &&
                  restarted.Notices == 1 && next.Status == "external", "one archive under duplicate confirmations");
        }

        private static void ArchiveGuardrails()
        {
            var empty = new Host();
            Check(empty.Lease().ArchiveTicket() == "" && empty.Records.WritableLocks == 0, "no record");
            var previous = new Host();
            var old = ChangedHost(previous);
            previous.Reset(Existing());
            Check(old.Status == "recoverable" && old.ArchiveTicket() == "", "original state remains recoverable");
            previous.Values[1] = Raw.Text(OwnedServer);
            previous.Adopt();
            Check(old.Status == "recoverable" && old.ArchiveTicket() == "", "lease state remains recoverable");
            var unsafeServers = new[] {
                "", " ", "anything", "127.0.0.1:17893", "localhost:17893", "[::1]:17893",
                "redirect.example:17893", "http=other:1234;https=localhost:17893",
                "https=other:1234;HTTP=[::ffff:127.0.0.1]:17893", "http=other:1234;ftp=127.0.0.1:17893",
                "http=other:1234;https=other:4567;socks=localhost:17893", "socks=host:17893;http=host:8888",
                "http=127.0.0.1:017893", "http=host:234;HTTP=other:4567", "http=host:234;unknown=other:4567",
                "http=host:234;;https=other:4567", "https=host:234;bad", "http=other:999;ftp=host",
                "localhost:0", "localhost:65536", "localhost:+333", "localhost:-333", "localhost:123 4",
                "host:8888;other:9999", "127.0.0.1:7897 localhost:17893", "http://localhost:123",
                "user@host:123", "host:345/path", "host:8888\r\n", "host:8888\0x", "%PROXY%:8888",
                "[::1%5]:123", "::1:234", "[oops]:8888", "host:123,localhost:17893", "http==localhost:7897",
                "999.999.999.999:9876", "127.1:9876", "0x7f000001:4567", "[::1]:17893][::1]:7897"
            };
            foreach (string server in unsafeServers) {
                var system = new Host();
                var lease = ChangedHost(system);
                system.Values[1] = Raw.Text(server);
                system.Adopt();
                Check(lease.ArchiveTicket() == "" && system.Records.Stored != null && system.Writes == 1 &&
                      system.Notices == 1 && !system.Records.Held, "unsafe or ambiguous endpoint not allowed");
            }
            foreach (var setup in new Action<Host>[] {
                h => h.Managed = true,
                h => h.HasScript = true,
                h => h.Values[3] = Raw.Text("https://wpad.invalid/" + Secret),
                h => h.Values[4] = Raw.Dword(1),
                h => h.UiFlags = 5,
                h => h.Flags = 7,
                h => h.UiFlags = 9,
                h => h.Flags = 11,
                h => h.Flags = 1,
                h => h.UiFlags = 1,
                h => h.UiFlags = 2,
                h => h.Flags = 0,
                h => h.Values[0] = Raw.Dword(2),
                h => h.Values[0] = Raw.Text("1"),
                h => h.Values[1] = new Raw(3,new byte[] {1, 2}),
                h => h.Values[2] = new Raw(1,new byte[] {1}),
                h => h.Values[3] = new Raw(1,new byte[] {1, 2}),
                h => h.Values[4] = new Raw(4,new byte[] {0}),
                h => h.Effective = OwnedServer,
                h => h.Effective = "new-alias:7787",
                h => h.Values[1] = Expand("%SERVER%:1234"),
                h => h.Reset(new[] { Raw.Dword(0), Raw.Text(OwnedServer), null, null, null }),
                h => { h.Reset(new Raw[5]); h.Effective = OwnedServer; },
                h => h.FailRead = true,
                h => h.Records.FailOpen = true,
                h => h.Records.FailRead = true
            }) {
                var system = new Host();
                var lease = ChangedHost(system);
                setup(system);
                Check(lease.ArchiveTicket() == "" && system.Records.Stored != null && system.Writes == 1 &&
                      system.Notices == 1 && !system.Records.Held, "managed, automated, unsafe or incomplete state blocked");
            }
        }

        // Another client may toggle WinINet off without clearing the HTTP
        // and HTTPS addresses we wrote. Only that exact transition can be
        // archived as an explicit choice to keep the current settings.
        private static void DisabledOrbitAddress()
        {
            foreach (var change in new Action<Host>[] {
                h => h.Values[0] = null,
                h => h.Values[0] = Raw.Text("0"),
                h => h.Values[1] = Expand(OwnedServer),
                h => h.Values[1] = Raw.Text("https=127.0.0.1:17893;http=127.0.0.1:17893"),
                h => h.Values[2] = Raw.Text("<local>"),
                h => h.Values[3] = Raw.Text("https://wpad.invalid/test"),
                h => h.Values[4] = Raw.Dword(1),
                h => h.Managed = true,
                h => h.HasScript = true,
                h => h.Flags = 3,
                h => h.UiFlags = 3,
                h => h.Flags = h.UiFlags = 9,
                h => h.Effective = "other:8080"
            }) {
                var host = new Host();
                host.Reset(Existing());
                var lease = host.Lease();
                lease.Acquire(17893);
                host.Values[0] = Raw.Dword(0);
                host.Adopt();
                change(host);
                bool manualOff;
                Check(lease.Status == "conflict" && lease.ArchiveTicket(out manualOff) == "" && !manualOff &&
                    host.Writes == 1 && host.Records.Stored != null && host.Records.Archived.Count == 0,
                    "disabled Orbit address with additional drift cannot be archived");
            }
            var original = new Host();
            original.Reset(new[] { Raw.Dword(0), Raw.Text(OwnedServer), null, null, null });
            var owner = original.Lease();
            owner.Acquire(17893);
            original.Values[0] = Raw.Dword(0);
            original.Adopt();
            Check(owner.Status == "recoverable" && owner.ArchiveTicket() == "",
                "return to an identical disabled original keeps the recovery path");
            original.Records.BeforeArchive = () => { original.Values[0] = Raw.Dword(1); original.Adopt(); };
            Check(!owner.ReconcileRestored() && original.Records.Stored != null &&
                original.Records.Archived.Count == 0 && original.Writes == 1 && original.Notices == 1,
                "same-port reconciliation cannot archive an intervening re-enable");

            var system = new Host();
            system.Reset(Existing());
            var current = system.Lease();
            current.Acquire(17893);
            system.Values[0] = Raw.Dword(0);
            system.Adopt();
            var disabled = Host.Clone(system.Values);
            byte[] journal = system.Records.Read();
            Check(current.Status == "conflict" && !current.Owned, "external disable ends ownership");
            bool isOff;
            string ticket = current.ArchiveTicket(out isOff);
            Check(ticket.Length == 32 && isOff && system.Records.Archived.Count == 0, "offer explicit archive only");
            Reject(() => current.Archive(ticket,false), "disabled address requires explicit confirmation");
            ticket = current.ArchiveTicket();
            system.Records.BeforeArchive = () => { system.Values[0] = Raw.Dword(1); system.Adopt(); };
            Reject(() => current.Archive(ticket,true), "proxy re-enabled during disabled archive");
            Check(current.Status == "recoverable" && journal.SequenceEqual(system.Records.Read()) &&
                system.Records.Archived.Count == 0 && system.Writes == 1 && system.Notices == 1,
                "race preserves newly enabled settings and original journal");
            system.Reset(disabled);
            var next = system.Lease();
            Check(next.Status == "conflict", "restart detects disabled retained address");
            next.Archive(next.ArchiveTicket(),true);
            Check(next.Status == "off" && ProxyLease.Equal(disabled,system.Values) &&
                system.Writes == 1 && system.Notices == 1 && system.Records.Stored == null &&
                journal.SequenceEqual(system.Records.Archived.Single()),
                "explicit archive preserves disabled address and original sealed record without a system write");
        }

        private static void ArchiveConfirmation()
        {
            var system = new Host();
            var lease = ChangedHost(system);
            string ticket = lease.ArchiveTicket();
            int locks = system.Records.WritableLocks;
            Reject(() => lease.Archive("",true), "empty ticket");
            Reject(() => lease.Archive(Secret,true), "unknown ticket");
            Reject(() => lease.Archive(ticket,false), "explicit confirmation required");
            Reject(() => lease.Archive(ticket,true), "cancelled confirmation no longer valid");
            Check(locks == system.Records.WritableLocks && system.Records.Stored != null, "no write lock without permission");
            ticket = lease.ArchiveTicket();
            system.Clock += 119999;
            Check(lease.ArchiveTicket() == ticket,"same token before expiry");
            system.Clock++;
            Reject(() => lease.Archive(ticket,true),"expired confirmation");
            ticket = lease.ArchiveTicket();
            system.Clock--;
            Reject(() => lease.Archive(ticket,true),"clock rollback");
            Check(locks == system.Records.WritableLocks, "expired requests never create a gate");
            ticket = lease.ArchiveTicket();
            system.Values[2] = Raw.Text("new bypass");
            string changed = lease.ArchiveTicket();
            Check(ticket != changed && changed != "", "new ticket even for harmless external edit");
            Reject(() => lease.Archive(ticket,true),"former ticket cannot authorize updated state");
            lease.Archive(changed,true);
            Check(system.Writes == 1 && system.Notices == 1 && system.Records.Archived.Count == 1,
                "only refreshed confirmation succeeded");

            foreach (var race in new Action<Host>[] {
                h => h.Values[2] = Raw.Text("new bypass"),
                h => h.Values[1] = Expand("127.0.0.1:7897"),
                h => { h.Values[1] = Raw.Text("other.example:8888"); h.Adopt(); },
                h => h.UiFlags = h.Flags = 2,
                h => h.Records.Stored = h.Records.Seal(h.Records.Open(h.Records.Stored)),
                h => h.Records.FailArchive = true,
                h => h.Records.FailOpen = true,
                h => h.Records.FailRead = true,
                h => h.FailRead = true,
                h => h.Records.BeforeArchive = () => h.Values[2] = Raw.Text("late bypass"),
                h => h.Records.BeforeArchive = () => h.Values[4] = Raw.Dword(1),
                h => h.Records.BeforeArchive = () => h.Records.Stored = h.Records.Seal(h.Records.Open(h.Records.Stored)),
                h => h.Records.BeforeArchive = () => h.Managed = true,
                h => h.Records.BeforeArchive = () => h.Clock += 120000
            }) {
                var host = new Host();
                var proposal = ChangedHost(host);
                string pending = proposal.ArchiveTicket();
                race(host);
                Reject(() => proposal.Archive(pending,true),"race or archive failure");
                Reject(() => proposal.Archive(pending,true),"failed ticket spent");
                Check(host.Records.Stored != null && !host.Records.Held && host.Records.Archived.Count == 0 &&
                      host.Records.Removed == 0 && host.Writes == 1 && host.Notices == 1,
                      "on failure keep protected backup, never exchange or notify");
            }
        }

        private static void ReviewedHandoff()
        {
            foreach(int enabled in new[]{0,1}){
                foreach(string stage in new[]{"status","review","prepare","read","journal","policy","busy","roundtrip",
                    "preflight unavailable","commit unavailable"}){
                    var h=LocalHost("127.0.0.1:7897",enabled);
                    var lease=h.Lease();
                    string expected=enabled==1?"external":"off";
                    var original=Host.Clone(h.Values);
                    var key=lease.TakeoverKey(expected);
                    var submit=lease.PrepareTakeover(17893,expected,enabled==0,key);
                    if(stage=="roundtrip"){
                        lease.Acquire(17893);
                        lease.Restore();
                    }else{
                        if(stage=="read")h.FailRead=true;
                        else if(stage=="journal"||stage.EndsWith(" unavailable"))h.Records.FailRead=true;
                        else if(stage=="policy")h.Managed=true;
                        else if(stage=="busy")h.Records.Stored=new byte[]{1};
                        else h.Values[2]=Raw.Text("changed bypass");
                        if(stage=="review")Check(lease.TakeoverKey(expected)!=key,"changed review");
                        else if(stage=="prepare"||stage=="preflight unavailable")
                            Reject(()=>lease.PrepareTakeover(17893,expected,false,key),"changed review at prepare");
                        else if(stage=="commit unavailable")Reject(()=>lease.Acquire(17893),"changed journal at commit");
                        else Check(lease.Status==(stage=="status"?expected:stage=="journal"||stage=="busy"?"conflict":"unsupported"),
                            "intervening observation "+stage);
                        h.FailRead=h.Records.FailRead=h.Managed=false;
                        h.Records.Stored=null;
                        h.Reset(original);
                    }
                    int writes=h.Writes,created=h.Records.Created,notices=h.Notices;
                    Reject(submit,"old decision must not revive after A-B-A "+stage);
                    Check(h.Writes==writes&&h.Notices==notices&&h.Records.Created==created&&!h.Records.Held&&
                        ProxyLease.Equal(original,h.Values),"stale approval cannot write or notify "+stage);
                    var fresh=lease.TakeoverKey(expected);
                    Check(fresh!=""&&fresh!=key,"fresh review after observed drift "+stage);
                    lease.PrepareTakeover(17893,expected,enabled==0,fresh)();
                    lease.Restore();
                    Check(h.Writes==writes+2&&ProxyLease.Equal(original,h.Values),"fresh handoff works "+stage);
                }
            }
            foreach(int enabled in new[]{0,1}){
                var h=LocalHost("127.0.0.1:7897",enabled);
                var lease=h.Lease();
                string expected=enabled==1?"external":"off";
                Check(lease.TakeoverKey(enabled==1?"off":"external")=="" &&
                    lease.TakeoverKey("owned")=="","cannot review a different proxy state");
                string first=lease.TakeoverKey(expected);
                Guid opaque;
                Check(Guid.TryParseExact(first,"N",out opaque) && opaque!=Guid.Empty &&
                    lease.TakeoverKey(expected)==first,"opaque stable marker for an unchanged view");
                foreach(var bad in new[]{"",first.Substring(1),Guid.NewGuid().ToString("N")})
                    Reject(()=>lease.PrepareTakeover(17893,expected,false,bad),"missing or unknown review marker");
                Reject(()=>h.Lease().PrepareTakeover(17893,expected,false,first),"marker belongs to one lease");
                var original=Host.Clone(h.Values);
                h.Values[1]=Raw.Text("127.0.0.1:7898");
                h.Adopt();
                Check(lease.Status==expected,"address changed within the same proxy category");
                Reject(()=>lease.PrepareTakeover(17893,expected,false,first),"address replaced before confirmation");
                string second=lease.TakeoverKey(expected);
                Check(second!="" && second!=first,"new address invalidates preview");
                h.Reset(original);
                Reject(()=>lease.PrepareTakeover(17893,expected,false,first),"observed A to B to A cannot reuse A");
                string fresh=lease.TakeoverKey(expected);
                Check(fresh!="" && fresh!=first && fresh!=second,"returning to A requires a fresh review");
                var submit=lease.PrepareTakeover(17893,expected,false,fresh);
                h.Values[2]=Raw.Text("edited after confirmation");
                var edited=Host.Clone(h.Values);
                Reject(submit,"edit after the grant was issued");
                Reject(submit,"a rejected grant remains consumed");
                Check(h.Writes==0 && h.Notices==0 && h.Records.Created==0 && !h.Records.Held &&
                    ProxyLease.Equal(edited,h.Values),"stale review cannot change the user's settings");
                string current=lease.TakeoverKey(expected);
                Check(current!="" && current!=fresh,"bypass change invalidates preview");
                h.Clock+=60000;
                Check(current==lease.TakeoverKey(expected),"preview lifetime is independent from the grant");
                var expired=lease.PrepareTakeover(17893,expected,false,current);
                h.Clock+=20001;
                Reject(expired,"expired grant for an unchanged preview");
                Check(h.Records.Created==0 && h.Writes==0,"expiry checked before the first write");
                var accepted=lease.PrepareTakeover(17893,expected,false,current);
                h.Clock+=20000;
                accepted();
                Check(lease.Owned && lease.TakeoverKey(expected)=="" && h.Writes==1,
                    "new confirmation accepted at the last valid millisecond");
                lease.Restore();
                Check(ProxyLease.Equal(edited,h.Values) && h.Writes==2 && h.Records.Stored==null,
                    "restore the newly reviewed state including the edited bypass");
                string restored=lease.TakeoverKey(expected);
                h.FailRead=true;
                Check(lease.TakeoverKey(expected)=="","failed read does not reuse a stale marker");
                h.FailRead=false;
                Check(lease.TakeoverKey(expected)!=restored,"unreadable state retires prior review");
            }
        }

        private static void StagedHandoff()
        {
            foreach(var before in new[]{new Raw[5],Existing()}){
                var h=new Host();
                h.Reset(before);
                var lease=h.Lease();
                string expected=lease.Status;
                var submit=lease.PrepareTakeover(17893,expected,expected=="off");
                Check(!h.Records.Held && h.Records.WritableLocks==0 && h.Writes==0 && h.Notices==0,
                      "only a snapshot before readiness");
                submit();
                Check(lease.Owned && h.Writes==1 && h.SavedBeforeWrite,"verified handoff");
                Reject(submit,"single use handoff");
                lease.Restore();
                Reject(submit,"used handoff cannot return");
                Check(h.Writes==2 && ProxyLease.Equal(before,h.Values),"handoff restored exact state");
            }
            var external=new Host();external.Reset(Existing());
            var manual=external.Lease();
            Reject(()=>manual.PrepareTakeover(17893,"off",false),"stale user prompt");
            Reject(()=>manual.PrepareTakeover(17893,"external",true),"login cannot replace other client");
            Reject(()=>manual.PrepareTakeover(17893,"owned",false),"unsupported lease state");
            Check(external.Writes==0 && external.Records.WritableLocks==0,"no writes before preflight");
            foreach(Action<Host> change in new Action<Host>[]{
                h=>{h.Values[1]=Raw.Text("proxy.example:3128");h.Adopt();},
                h=>h.Values[2]=Raw.Text("changed bypass"),
                h=>h.Values[4]=null,
                h=>h.UiFlags=2,
                h=>h.Effective="other.example:9090",
                h=>h.Managed=true,
                h=>h.HasScript=true,
                h=>h.FailRead=true,
                h=>h.Clock+=20001,
                h=>h.Clock--,
                h=>h.Records.Stored=new byte[]{1,2,3,4},
                h=>h.BeforeExchange=()=>{h.Values[1]=Raw.Text("new.example:3128");h.Adopt();}
            }){
                var h=new Host();h.Reset(Existing());
                var submit=h.Lease().PrepareTakeover(17893,"external",false);
                change(h);
                Reject(submit,"settings changed between preflight and acquisition");
                Reject(submit,"failure consumed original confirmation");
                Check(h.Writes==0 && h.Notices==0 && !h.Records.Held,"never override an intervening edit");
            }
            var inactive=new Host();
            var login=inactive.Lease().PrepareTakeover(17893,"off",true);
            inactive.Values[1]=Raw.Text("127.0.0.1:7897");
            Reject(login,"dormant address changed even though proxy still off");
            Check(inactive.Writes==0 && inactive.Records.Created==0,"no automatic takeover after dormant change");
            var blocked=new Host();
            blocked.Lease().Acquire(17893);blocked.Records.Crash();
            Reject(()=>blocked.Lease().PrepareTakeover(17893,"external",false),"interrupted record");
            Check(blocked.Writes==1&&blocked.Records.Stored!=null,"retain interrupted record");
        }

        private static Host LocalHost(string server="127.0.0.1:7897", int enabled=1)
        {
            var host = new Host();
            var state = Existing();
            state[0] = Raw.Dword(enabled);
            state[1] = Raw.Text(server);
            host.Reset(state);
            return host;
        }

        private static void GuardedExchange()
        {
            foreach(string stage in new[]{"revoked","listener","vault","effective","policy","ui"}){
                var host=LocalHost();
                var lease=host.Lease();
                var write=lease.PrepareTakeover(17893,"external",false,null,restoring=>{
                    Check(!restoring&&host.Records.Stored!=null,"guard runs after durable record");
                    if(stage=="vault")host.Records.Stored[0]^=7;
                    if(stage=="effective")host.Effective="changed.example:9443";
                    if(stage=="policy")host.Managed=true;
                    if(stage=="ui")host.UiFlags=2;
                    return stage!="revoked";
                },()=>stage!="listener");
                Reject(write,"last pre-commit check "+stage);
                Check(host.Writes==0&&host.Notices==0&&!host.Records.Held&&
                    ((host.Records.Stored!=null)==(stage=="vault")),"failed commit preserves intervening state "+stage);
            }
            foreach(string stage in new[]{"listener","dismissed","vault","effective","policy","ui"}){
                var host=LocalHost();
                var lease=host.Lease();
                bool ready=true;
                lease.PrepareTakeover(17893,"external",false,null,null,()=>ready)();
                Reject(()=>lease.RestoreIf(()=>{
                    if(stage=="listener")ready=false;
                    if(stage=="vault")host.Records.Stored[0]^=4;
                    if(stage=="effective")host.Effective="changed.example:9443";
                    if(stage=="policy")host.Managed=true;
                    if(stage=="ui")host.UiFlags=2;
                    return stage!="dismissed";
                }),"final restore change "+stage);
                Check(host.Writes==1&&host.Notices==1&&host.Records.Stored!=null,"no stale restore "+stage);
                if(stage=="listener"||stage=="dismissed"){
                    Check(lease.Owned,"a failed approval does not discard the return guard");
                    if(!ready)Reject(lease.Restore,"retry rejects replaced original");
                    ready=true;lease.Restore();
                    Check(host.Writes==2&&host.Records.Stored==null,"new valid return "+stage);
                }
            }
            var pending=LocalHost();
            var owner=pending.Lease();
            bool present=true;
            pending.FailedNotices=1;
            pending.AfterExchange=()=>present=false;
            Reject(owner.PrepareTakeover(17893,"external",false,null,null,()=>present),"prior disappeared mid-commit");
            Check(owner.Status=="recoverable"&&pending.Writes==1&&pending.Notices==1,"journal survives incomplete commit");
            Reject(owner.Recover,"same-process recovery still checks the original listener");
            Check(pending.Writes==1&&pending.Notices==1,"missing prior cannot be enabled");
            present=true;owner.Recover();
            Check(pending.Writes==2&&owner.Status=="external","pending recovery after prior returns");
            owner.PrepareTakeover(17893,"external",false,null,null,()=>present)();
            present=false;
            owner.RetireLocal(owner.LocalExitTicket(),true);
            owner.Restore();
            Check(owner.Status=="off"&&pending.Writes==4,"confirmed retirement supersedes previous identity");
            owner.AcquireIfOff(17893);
            owner.Restore();
            Check(owner.Status=="off"&&pending.Writes==6,"new ordinary lease does not inherit previous identity");
        }

        private static void LocalRetirement()
        {
            foreach (string address in new[]{
                "127.0.0.1:7897", "[::1]:65535", "http=127.0.0.1:1;https=127.0.0.1:1",
                "HTTPS=[::1]:7897;HTTP=[::1]:7897;", "http=127.0.0.1:7897;https=127.0.0.1:7897"
            }) {
                var host = LocalHost(address);
                var lease = host.Lease();
                var original = Host.Clone(host.Values);
                Check(!lease.LocalRetired && lease.LocalExitTicket()=="" && host.Records.WritableLocks==0,
                    "no local exit grant before takeover");
                lease.Acquire(17893);
                var active = Host.Clone(host.Values);
                var blob = host.Records.Read();
                var ticket = lease.LocalExitTicket();
                Guid parsed;
                Check(Guid.TryParseExact(ticket,"N",out parsed) && lease.Owned && ticket==lease.LocalExitTicket() &&
                    host.Lease().LocalExitTicket()=="" && !lease.LocalRetired, "stable owner-only opaque exit ticket");
                Reject(()=>lease.RetireLocal(ticket,false), "explicit local exit confirmation required");
                Reject(()=>lease.RetireLocal(ticket,true), "refused request consumed");
                Check(lease.Owned && !lease.LocalRetired && host.Records.Read().SequenceEqual(blob) &&
                    host.Records.Archived.Count==0, "refusal preserved original target");
                ticket = lease.LocalExitTicket();
                lease.RetireLocal(ticket,true);
                Check(lease.Owned && lease.LocalRetired && lease.LocalExitTicket()=="" &&
                    host.Records.Held && host.Records.Archived.Single().SequenceEqual(blob) &&
                    !host.Records.Stored.SequenceEqual(blob), "retirement kept original encrypted archive");
                Check(host.Writes==1 && host.Notices==1 && ProxyLease.Equal(host.Values,active) &&
                    host.Effective==OwnedServer, "retirement did not modify running system proxy");
                Reject(()=>lease.RetireLocal(ticket,true), "cannot retire twice");
                lease.Restore();
                original[0]=Raw.Dword(0);
                Check(!lease.LocalRetired && lease.Status=="off" && ProxyLease.Equal(original,host.Values) &&
                    host.Writes==2 && host.Notices==2 && host.Records.Stored==null, "exit changed only original enable bit");
                lease.AcquireIfOff(17893);
                Check(lease.Owned && !lease.LocalRetired && lease.LocalExitTicket()=="", "next login starts with clean disabled target");
                lease.Restore();
                Check(lease.Status=="off" && ProxyLease.Equal(original,host.Values), "next normal exit also stays off");
            }

            var interrupted = LocalHost();
            var disabled = Host.Clone(interrupted.Values);
            disabled[0] = Raw.Dword(0);
            var live = interrupted.Lease();
            live.Acquire(17893);
            live.RetireLocal(live.LocalExitTicket(),true);
            interrupted.Records.Crash();
            var restart = interrupted.Lease();
            Check(!restart.LocalRetired && restart.LocalExitTicket()=="" && restart.Status=="recoverable" &&
                interrupted.Writes==1 && interrupted.Notices==1, "new process must explicitly recover");
            restart.Recover();
            Check(restart.Status=="off" && ProxyLease.Equal(disabled,interrupted.Values) &&
                interrupted.Records.Archived.Count==1, "original record format honors retirement after crash");

            var normal = LocalHost();
            var before = Host.Clone(normal.Values);
            var defaultLease = normal.Lease();
            defaultLease.Acquire(17893);
            var stale = defaultLease.LocalExitTicket();
            defaultLease.Restore();
            Check(ProxyLease.Equal(before,normal.Values) && normal.Records.Archived.Count==0,
                "merely showing the option never changes default restoration");
            defaultLease.Acquire(17893);
            Check(stale!=defaultLease.LocalExitTicket(), "new acquisition new exit ticket");
            Reject(()=>defaultLease.RetireLocal(stale,true), "old ticket cannot authorize a new lease");
            defaultLease.Restore();
            Check(ProxyLease.Equal(before,normal.Values), "replay left old proxy intact");
        }

        private static void LocalGuardrails()
        {
            foreach (string address in new[]{
                "localhost:7897","127.1:7897","127.0.0.2:7897","0x7f000001:7897",
                "127.0.0.1:17893","[::1]:17893","127.0.0.1:0","127.0.0.1:65536","127.0.0.1:07897",
                "127.0.0.1:+7897","[::ffff:127.0.0.1]:7897","[::1]:7897 ","example.invalid:7897",
                "127.0.0.1:7897@remote:7897","http=127.0.0.1:7897","https=127.0.0.1:7897",
                "http=127.0.0.1:7897;https=127.0.0.1:7898","http=127.0.0.1:7897;https=[::1]:7897",
                "http=127.0.0.1:7897;https=remote:7897","http=127.0.0.1:7897;;https=127.0.0.1:7897"
            }){
                var host = LocalHost(address);
                var lease = host.Lease();
                lease.Acquire(17893);
                Check(lease.LocalExitTicket()=="" && lease.Owned && !lease.LocalRetired, "ineligible local address");
                Reject(()=>lease.RetireLocal("",true), "no implicit retirement");
                lease.Restore();
                Check(host.Records.Archived.Count==0 && Raw.Flag(host.Values[0])==1 &&
                    Raw.StringOf(host.Values[1])==address, "normal external restore retained");
            }
            var inactive=LocalHost("127.0.0.1:7897",0);
            var login=inactive.Lease();
            login.AcquireIfOff(17893);
            Check(login.LocalExitTicket()=="" && login.Owned,"already disabled does not need a migration grant");
            login.Restore();
            var timed = LocalHost();
            var owner = timed.Lease();
            owner.Acquire(17893);
            var ticket = owner.LocalExitTicket();
            timed.Clock+=119999;
            Check(ticket==owner.LocalExitTicket(), "exit ticket stable within window");
            timed.Clock++;
            Reject(()=>owner.RetireLocal(ticket,true), "expired exit ticket");
            var renewed = owner.LocalExitTicket();
            Check(ticket!=renewed && renewed!="", "expiry issues new exit ticket");
            timed.Clock--;
            Reject(()=>owner.RetireLocal(renewed,true), "clock reversal rejected");
            timed.Clock++;
            Reject(()=>owner.RetireLocal(renewed,true), "failed exit ticket consumed");
            owner.Restore();

            foreach(Action<Host> change in new Action<Host>[]{
                h=>h.Managed=true, h=>h.HasScript=true, h=>h.Effective="127.0.0.1:7897",
                h=>h.Values[2]=Raw.Text("changed"), h=>h.Values[4]=Raw.Dword(1),
                h=>h.UiFlags=2, h=>h.Flags=h.UiFlags=2,
                h=>h.Records.Stored=h.Records.Seal(h.Records.Open(h.Records.Stored)),
                h=>h.Records.FailOpen=true, h=>h.Records.FailRead=true,
                h=>h.Records.FailSeal=true, h=>h.FailRead=true, h=>h.Records.FailArchive=true,
                h=>h.Records.BeforeReplace=()=>h.Managed=true,
                h=>h.Records.BeforeReplace=()=>h.Clock+=120000,
                h=>h.Records.BeforeReplace=()=>h.Effective="other:3128",
                h=>h.Records.BeforeReplace=()=>h.Records.Stored=h.Records.Seal(h.Records.Open(h.Records.Stored)),
                h=>h.Records.BeforeReplace=()=>h.Records.FailOpen=true
            }){
                var host = LocalHost();
                var lease = host.Lease();
                lease.Acquire(17893);
                var key = lease.LocalExitTicket();
                change(host);
                Reject(()=>lease.RetireLocal(key,true), "reject stale local exit request or storage fault");
                Reject(()=>lease.RetireLocal(key,true), "failed local exit request cannot be replayed");
                Check(!lease.LocalRetired && host.Records.Archived.Count==0 && host.Writes==1 && host.Notices==1,
                    "retirement failure preserved Windows settings");
            }
        }

        private static void LocalCommitRaces()
        {
            foreach(bool throwAfter in new[]{false,true}){
                var host = LocalHost();
                var lease = host.Lease();
                lease.Acquire(17893);
                var ticket = lease.LocalExitTicket();
                if(throwAfter)host.Records.AfterReplace=()=>{throw new IOException(Secret);};
                else host.Records.FailArchive=true;
                Reject(()=>lease.RetireLocal(ticket,true), "storage exception before or after atomic publication");
                Check(lease.Owned && lease.LocalRetired==throwAfter && host.Writes==1 && host.Notices==1,
                    "live owner follows actual committed record");
                lease.Restore();
                Check(lease.Status==(throwAfter?"off":"external"), "restore follows actual disk state");
            }
            var uncertain = LocalHost();
            var underTest = uncertain.Lease();
            underTest.Acquire(17893);
            var key = underTest.LocalExitTicket();
            uncertain.Records.AfterReplace=()=>uncertain.Records.FailRead=true;
            Reject(()=>underTest.RetireLocal(key,true), "unreadable post-commit state");
            uncertain.Records.FailRead=false;
            Check(!underTest.LocalRetired && underTest.Status=="recoverable" && !uncertain.Records.Held,
                "uncertain publication defers to explicit recovery");
            underTest.Recover();
            Check(underTest.Status=="off" && Raw.StringOf(uncertain.Values[1])=="127.0.0.1:7897",
                "post-commit recovery keeps disabled local endpoint");

            var race = LocalHost();
            var contested = race.Lease();
            contested.Acquire(17893);
            var stale = contested.LocalExitTicket();
            race.Records.AfterReplace=()=>race.Reset(Existing());
            Reject(()=>contested.RetireLocal(stale,true), "foreign proxy edit after file replace");
            Reject(contested.Restore, "foreign settings cannot be overwritten");
            Check(contested.Status=="conflict" && !contested.LocalRetired && ProxyLease.Equal(Existing(),race.Values) &&
                race.Writes==1 && race.Notices==1,"honor external settings after simultaneous edit");

            var parallel=LocalHost();
            var only=parallel.Lease();
            only.Acquire(17893);
            var ticketOnce=only.LocalExitTicket();
            int grants=0;
            Parallel.For(0,12,i=>{
                try{only.RetireLocal(ticketOnce,true);System.Threading.Interlocked.Increment(ref grants);}
                catch(InvalidOperationException){ }
            });
            Check(grants==1 && only.LocalRetired && parallel.Records.Archived.Count==1 && parallel.Writes==1 &&
                parallel.Notices==1, "exactly one concurrent retirement");
            only.Restore();
        }

        private static void RestoredRecords()
        {
            foreach(var before in new[]{
                new Raw[5], Existing(),
                new[]{Raw.Dword(0),Raw.Text(OwnedServer),Raw.Text("<local>"),null,null},
                new[]{Raw.Dword(1),Raw.Text("127.0.0.1:7897"),Raw.Text("<local>"),null,null},
                new[]{Raw.Dword(0),Raw.Text("127.0.0.1:7897"),null,null,null}
            }){
                var host=new Host();
                host.Reset(before);
                var owner=host.Lease();
                owner.Acquire(17893);
                var original=(byte[])host.Records.Stored.Clone();
                Check(!owner.ReconcileRestored() && owner.Owned, "never reconcile a live lease");
                host.Reset(before);
                Check(!host.Lease().ReconcileRestored(), "another session owns the backup");
                Check(owner.Status=="recoverable" && !host.Records.Held, "recognize drift to original");
                Check(owner.ReconcileRestored() && !owner.ReconcileRestored(), "reconcile once");
                Check(owner.Status==(Raw.Flag(before[0])==1?"external":"off") &&
                    host.Records.Archived.Single().SequenceEqual(original) && host.Records.Stored==null &&
                    host.Writes==1 && host.Notices==1 && ProxyLease.Equal(host.Values,before), "encrypted archive only");
                owner.Acquire(17893);owner.Restore();
                Check(ProxyLease.Equal(host.Values,before),"reacquire after reconciliation");
            }
            foreach(Action<Host> change in new Action<Host>[]{
                h=>h.Values[2]=Raw.Text("changed"),
                h=>h.Effective="127.0.0.1:17893",
                h=>h.UiFlags=1,
                h=>h.Managed=true,
                h=>h.HasScript=true,
                h=>h.Records.FailRead=true,
                h=>h.Records.FailOpen=true,
                h=>h.Records.FailArchive=true,
                h=>h.Records.BeforeArchive=()=>h.Effective="127.0.0.1:17893",
                h=>h.Records.BeforeArchive=()=>h.Values[2]=Raw.Text("late change"),
                h=>h.Records.BeforeArchive=()=>h.Records.Stored=h.Records.Seal(h.Records.Open(h.Records.Stored))
            }){
                var host=new Host();
                host.Reset(Existing());
                host.Lease().Acquire(17893);
                host.Records.Crash();
                host.Reset(Existing());
                change(host);
                Check(!host.Lease().ReconcileRestored() && host.Records.Stored!=null && host.Records.Archived.Count==0 &&
                      !host.Records.Held && host.Writes==1 && host.Notices==1, "drift or storage error keeps backup");
            }
            var loop=new Host();
            var same=new[]{Raw.Dword(1),Raw.Text("127.0.0.1:17893"),null,null,null};
            loop.Reset(same);loop.Lease().Acquire(17893);loop.Records.Crash();
            Check(!loop.Lease().ReconcileRestored(),"pending takeover cannot be archived");
            loop.Reset(same);
            Check(!loop.Lease().ReconcileRestored() && loop.Records.Stored!=null,"port still in use");
        }

#if LEASE_FILE_QA
        private static void SyntheticReplacement()
        {
            // No host, proxy settings or protection provider are instantiated.
            // Exercise the production filesystem primitive with opaque bytes.
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"lease-temp-"+Guid.NewGuid().ToString("N"));
            var type=typeof(ProxyLease).GetNestedType("UserVault",System.Reflection.BindingFlags.NonPublic);
            var vault=(ProxyLease.IVault)Activator.CreateInstance(type,
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,null,new object[]{root},null);
            var store=(ProxyLease.IRetirementVault)vault;
            byte[] a=Guid.NewGuid().ToByteArray(),b=Guid.NewGuid().ToByteArray(),c=Guid.NewGuid().ToByteArray();
            string file=Path.Combine(root,"proxy-lease-v1.dpapi");
            using(vault.Lock(true)){
                vault.Create(a);
                bool rejected=false;
                try{store.ReplaceAndArchive(a,b,()=>{throw new IOException();});}catch(IOException){rejected=true;}
                Check(rejected && vault.Read().SequenceEqual(a) && Directory.GetFiles(root,"*.tmp").Length==0,
                    "failed final check removed private staging file");
                rejected=false;
                using(var busy=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    try{store.ReplaceAndArchive(a,b,()=>{});}catch(IOException){rejected=true;}
                }
                Check(rejected && vault.Read().SequenceEqual(a) && Directory.GetFiles(root,"*.dpapi").Length==1,
                    "file sharing error retains original active record");
                rejected=false;
                try{store.ReplaceAndArchive(a,b,()=>File.WriteAllBytes(file,c));}
                catch(InvalidDataException){rejected=true;}
                Check(rejected && vault.Read().SequenceEqual(c) && Directory.GetFiles(root,"*.tmp").Length==0,
                    "unexpected primary changed during recheck");
                rejected=false;
                try{store.ReplaceAndArchive(c,b,()=>File.WriteAllBytes(Directory.GetFiles(root,"*.tmp").Single(),a));}
                catch(InvalidDataException){rejected=true;}
                Check(rejected && vault.Read().SequenceEqual(c) && Directory.GetFiles(root,"*.dpapi").Length==1,
                    "unexpected staging change cannot be published");
                int callbacks=0;
                store.ReplaceAndArchive(c,b,()=>callbacks++);
                var archive=Directory.GetFiles(root,"*.archived-*.dpapi").Single();
                Check(callbacks==1 && vault.Read().SequenceEqual(b) && File.ReadAllBytes(archive).SequenceEqual(c),
                    "atomic primary and archive contain exact bytes");
                store.ReplaceAndArchive(b,a,()=>callbacks++);
                var archives=Directory.GetFiles(root,"*.archived-*.dpapi");
                Check(callbacks==2 && vault.Read().SequenceEqual(a) && archives.Length==2 &&
                    File.ReadAllBytes(archive).SequenceEqual(c) && File.ReadAllBytes(archives.Single(x=>x!=archive)).SequenceEqual(b)
                    && Directory.GetFiles(root,"*.tmp").Length==0,"later archive preserved original backup");
                vault.Remove(a);
                foreach(string path in archives)File.Delete(path);
            }
            Directory.Delete(root,false);
        }
#endif

        private static int Main()
        {
            try {
                Check(!ProxyLease.ScriptActive(3,3), "disabled cached PAC URL is not an active script");
                Check(!ProxyLease.ScriptActive(1,1), "direct only");
                Check(ProxyLease.ScriptActive(5,3), "effective PAC flag");
                Check(ProxyLease.ScriptActive(3,7), "UI PAC flag");
                RoundTrips();
                RetainedTrial();
                LoginAcquisition();
                Unsupported();
                Drift();
                Interrupted();
                Failures();
                Corruption();
                ArchiveSuccess();
                ArchiveGuardrails();
                DisabledOrbitAddress();
                ArchiveConfirmation();
                StagedHandoff();
                ReviewedHandoff();
                GuardedExchange();
                RestoredRecords();
                LocalRetirement();
                LocalGuardrails();
                LocalCommitRaces();
#if LEASE_FILE_QA
                SyntheticReplacement();
                Console.WriteLine("ProxyLease: PASS {0} assertions (memory and isolated synthetic files)", checks);
#else
                Console.WriteLine("ProxyLease: PASS {0} assertions (memory only)", checks);
#endif
                return 0;
            } catch (Exception problem) {
                Console.Error.WriteLine(problem);
                return 1;
            }
        }
    }
}
