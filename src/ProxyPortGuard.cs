using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;

namespace Orbit
{
    internal sealed partial class ProxyLease
    {
        // A successful TCP bind does not prove that the port is unreferenced.
        // Collect only explicit local manual targets, even for split mappings
        // that are deliberately unsupported for taking over a Windows lease.
        // Never resolve a host, request a PAC, or change a pending lease.
        private static bool IsLocalTarget(string hostName)
        {
            if(hostName.Equals("localhost",StringComparison.OrdinalIgnoreCase)||
                hostName.Equals("localhost.",StringComparison.OrdinalIgnoreCase))return true;
            if(hostName.Length<1||hostName.Length>128)return false;
            if(hostName[0]=='['&&hostName[hostName.Length-1]==']')
                hostName=hostName.Substring(1,hostName.Length-2);
            IPAddress address;
            if(!IPAddress.TryParse(hostName,out address))return false;
            if(address.IsIPv4MappedToIPv6)address=address.MapToIPv4();
            return IPAddress.IsLoopback(address)||address.Equals(IPAddress.Any)||address.Equals(IPAddress.IPv6Any);
        }

        private static void AddTarget(HashSet<int> ports,string item)
        {
            string target=item.Substring(item.IndexOf('=')+1).Trim();
            int scheme=target.IndexOf("://",StringComparison.Ordinal);
            if(scheme>=0)target=target.Substring(scheme+3);
            int slash=target.IndexOf('/');
            if(slash>=0)target=target.Substring(0,slash);
            int colon=target.LastIndexOf(':');
            int start=target.LastIndexOf('@')+1;
            int port;
            if(colon<=start||!Int32.TryParse(target.Substring(colon+1).Trim(),NumberStyles.None,
                CultureInfo.InvariantCulture,out port)||port<=0||port>65535)return;
            if(IsLocalTarget(target.Substring(start,colon-start).Trim()))ports.Add(port);
        }

        private static void AddLocalTargets(HashSet<int> ports,string server)
        {
            if(String.IsNullOrWhiteSpace(server))return;
            char[] spaces={' ','\t','\r','\n'};
            foreach(string item in server.Split(';')){
                AddTarget(ports,item);
                if(item.IndexOfAny(spaces)>=0)
                    foreach(string part in item.Split(spaces,StringSplitOptions.RemoveEmptyEntries))AddTarget(ports,part);
            }
        }

        internal static HashSet<int> LocalTargets(State state)
        {
            var ports=new HashSet<int>();
            if(state==null)throw new FormatException("暂时无法核对 Windows 系统代理端口，请稍后再试。");
            bool manual=((state.Flags|state.UiFlags)&2)!=0;
            if(manual)AddLocalTargets(ports,state.EffectiveServer);
            if(state.Values!=null&&state.Values.Length==Names.Length&&
                (manual||Raw.Flag(state.Values[Enable])==1))
                AddLocalTargets(ports,Raw.StringOf(state.Values[Server]));
            return ports;
        }

        internal HashSet<int> ReadLocalTargets()
        {
            try{
                State snapshot=null;
                try{snapshot=host.Read();}catch{if(!(host is WindowsHost))throw;}
                // The normal takeover reader intentionally returns early under
                // policy. WinINet still exposes the effective manual target.
                if((snapshot==null||snapshot.Managed)&&host is WindowsHost){
                    snapshot=new State();
                    WindowsHost.ReadWinInet(snapshot);
                }
                return LocalTargets(snapshot);
            }catch{throw new FormatException("暂时无法核对 Windows 系统代理端口，请稍后再试。");}
        }
    }
}
