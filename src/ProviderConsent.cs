using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The confirmation ticket and the catalog remain in the controller. A
    // WebView row can only select a numbered entry in this exact catalog.
    internal sealed partial class ProviderCatalog
    {
        internal bool CanRemember(OrbitProfile p)
        {
            if (String.IsNullOrEmpty(p.Url) || !items.Any(e=>e.Kind=="https")) return false;
            try { ProfileStore.ProviderHost(p.Url); return true; }
            catch (ProfileStoreException) { return false; }
        }

        // Hash the same bounded tree that drives composition. Binary type tags
        // and length prefixes keep scalar, key and container boundaries exact.
        // Comments, YAML quoting and unrelated host settings need not match.
        private static void WritePart(BinaryWriter w,object value)
        {
            if (value==null) { w.Write((byte)0); return; }
            if (value is string) { w.Write((byte)1); w.Write((string)value); return; }
            var list=value as IList;
            if (list!=null) {
                w.Write((byte)2);
                w.Write(list.Count);
                foreach (object child in list) WritePart(w,child);
                return;
            }
            var map=value as Map;
            if (map==null) throw new SourceReviewException("来源声明无效，请手动检查。");
            w.Write((byte)3);
            w.Write(map.Count);
            foreach (var item in map) {
                w.Write(item.Key);
                WritePart(w,item.Value);
            }
        }

        private static string Fingerprint(Action<BinaryWriter> write)
        {
            try {
                using (var sha=SHA256.Create())
                using (var stream=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write)) {
                    using (var writer=new BinaryWriter(stream,StrictUtf8,true)) write(writer);
                    stream.FlushFinalBlock();
                    return Convert.ToBase64String(sha.Hash);
                }
            } catch (EncoderFallbackException) {
                throw new SourceReviewException("来源声明包含无效字符，请手动检查。");
            }
        }

        private string Manifest(OrbitProfile owner)
        {
            return Fingerprint(w=>{
                w.Write("Orbit.ProviderConsent/1");
                w.Write(owner.Id);
                w.Write(owner.Url);
                // Include unselected declarations and all rules and node/group
                // uses. A new, removed or repurposed source stops the entire
                // batch before its first DNS request, even if it appears last.
                foreach (string section in new[]{"proxies","nodes","proxy-providers","proxy-groups","rule-providers","rules"}) {
                    w.Write(config.ContainsKey(section));
                    WritePart(w,Value(config,section));
                }
                w.Write(items.Count);
                foreach (var e in items) {
                    w.Write(e.Id);
                    w.Write(e.Key);
                    w.Write(e.Kind);
                    w.Write(e.Rule);
                    w.Write(e.Behavior);
                    w.Write(e.Format);
                }
                // Preserve the existing byte stream for profiles without
                // sub-rules. Bind all uses (including table-only redirects)
                // before any remembered provider may be read.
                if(config.ContainsKey("sub-rules")){
                    w.Write("Orbit.SubRules/1");
                    WritePart(w,Value(config,"sub-rules"));
                }
            });
        }

        private static string SourceKey(string manifest,Entry e)
        {
            return Fingerprint(w=>{
                w.Write(manifest);
                w.Write(e.Id);
                w.Write(e.Key);
                w.Write(e.Rule);
                w.Write(e.Url);
            });
        }

        private HashSet<string> GrantedIds(OrbitProfile p)
        {
            var grant=p.Consent;
            if (!p.UsesExternal || grant==null || !grant.BelongsTo(p) || !CanRemember(p) ||
                grant.Manifest!=Manifest(p)) return null;
            var selected=new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in items)
                if (e.Kind=="https" && grant.Contains(SourceKey(grant.Manifest,e))) selected.Add(e.Id);
            return selected.Count==grant.Count ? selected : null;
        }

        internal object[] SummaryFor(OrbitProfile profile)
        {
            return Describe(GrantedIds(profile));
        }

        internal async Task<Merged> ComposeConfirmedAsync(ProfileStore store,OrbitProfile p,Map message,
            bool canFetch,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!RequiresDecision || !Object.Equals(Value(message,"confirmed"),true))
                throw new FormatException("请先确认要读取的来源。");
            var remember=new HashSet<string>(StringComparer.Ordinal);
            var requested=ValidateSelection(message,canFetch && store!=null,remember);
            SourceConsent grant=null;
            if (remember.Count>0) {
                if (!CanRemember(p)) throw new FormatException("本地配置不能授权定时读取来源。");
                string manifest=Manifest(p);
                var keys=items.Where(e=>remember.Contains(e.Id)).Select(e=>SourceKey(manifest,e));
                // If even one file or one-time HTTPS selection was used, the
                // saved snapshot cannot safely be re-created in the background.
                grant=new SourceConsent(p,manifest,keys,remember.Count==requested.Count);
            }
            var merged=await ComposeSelectedAsync(store,requested,remember,null,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            // Change only the uncommitted preview, and only after every selected
            // transfer has succeeded. Scheduling is a separate explicit choice.
            if (grant==null || !grant.Complete || !grant.SameAs(p.Consent)) p.Interval=0;
            p.UsesExternal=true;
            p.Consent=grant;
            return merged;
        }

        internal async Task<Merged> ComposeScheduledAsync(ProfileStore store,OrbitProfile p,
            bool canFetch,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!canFetch || store==null || !p.UsesExternal || !p.CanSchedule || p.Interval<=0)
                throw new SourceReviewException("定时更新缺少来源授权，请手动检查并确认。");
            var selected=GrantedIds(p);
            if (selected==null)
                throw new SourceReviewException("订阅来源、节点或规则用途已变化，未读取附加来源。请手动检查并重新授权。");
            // Reconstruct only previously granted HTTPS rows. There is no path
            // or text input, and no way to supply a new URL from a timer.
            var requested=selected.ToDictionary(id=>id,id=>"",StringComparer.Ordinal);
            Action verify=store.ConsentGuard(p);
            var merged=await ComposeSelectedAsync(store,requested,selected,verify,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            verify();
            return merged;
        }
    }
}
