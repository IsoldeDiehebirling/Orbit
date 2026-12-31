#if ORBIT_PRIVACY
using System;
using System.Net;

namespace Orbit
{
    // Session-only. One bound, verified egress pair at a time. No strings
    // from this model are persisted and only masked addresses cross into JS.
    internal sealed class PrivacyWatch
    {
        private string acceptedPath, acceptedIp, observedPath, observedIp;
        private long seen;
        internal string Phase {get; private set;}
        internal string Revision {get; private set;}
        internal bool Enabled {get{return Phase!="off";}}
        internal bool Allow {get{return Phase=="ok";}}
        internal string Baseline {get{return Mask(acceptedIp);}}
        internal string Current {get{return Mask(observedIp);}}
        internal string Path {get{return observedPath;}}
        internal bool HasReference {get{return acceptedPath!=null;}}
        internal PrivacyWatch(){Disable();}
        private static string Mask(string ip)
        {
            if(String.IsNullOrEmpty(ip))return "";
            int i=ip.LastIndexOf('.');
            if(i>0)return ip.Substring(0,i+1)+"•••";
            byte[] raw=IPAddress.Parse(ip).GetAddressBytes();
            return ((raw[0]<<8)+raw[1]).ToString("x")+":"+((raw[2]<<8)+raw[3]).ToString("x")+":••••";
        }
        private void Change(string phase)
        {
            Phase=phase;Revision=Guid.NewGuid().ToString("N");
        }
        internal void Disable()
        {
            acceptedPath=acceptedIp=observedPath=observedIp=null;seen=0;Change("off");
        }
        internal void Enable(){if(!Enabled)Change("checking");}
        internal void Invalidate(bool unknown)
        {
            if(!Enabled)return;
            observedPath=observedIp=null;seen=0;Change(unknown?"unknown":"checking");
        }
        internal void Observe(string path,string ip,long now)
        {
            if(!Enabled)return;
            IPAddress addr;
            if(String.IsNullOrEmpty(path)||!IPAddress.TryParse(ip,out addr)){
                Invalidate(true);return;
            }
            ip=addr.ToString();
            bool repeat=observedPath==path&&observedIp==ip&&now>=seen&&(Phase=="changed"||now-seen<=30000);
            observedPath=path;observedIp=ip;seen=now;
            if(!HasReference)Change("first");
            else if(acceptedPath==path&&acceptedIp==ip)Change("ok");
            else if(repeat)Change("changed");
            else Change("checking");
        }
        internal bool Fresh(long now){return observedIp!=null&&now>=seen&&now-seen<=60000;}
        internal bool Accept(string revision,string path,long now)
        {
            if((Phase!="first"&&Phase!="changed")||Revision!=revision||!Fresh(now)||
                String.IsNullOrEmpty(path)||path!=observedPath)return false;
            acceptedPath=observedPath;acceptedIp=observedIp;Change("ok");return true;
        }
    }
}
#endif
