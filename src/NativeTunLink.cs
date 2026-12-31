#if ORBIT_TUN_NATIVE
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Creating the optional worker, arming its physical egress, creating the
    // adapter, and installing volatile routes are four separate transitions.
    internal sealed class NativeTunLink
    {
        private readonly int port;
        private readonly Func<bool> owner;
        private readonly Action changed;
        private readonly Func<ITunCommand> launch;
#if ORBIT_TUN_BROKER
        private readonly Func<CancellationToken, ITunCommand> request;
#endif
        private readonly Func<string,int,bool> released;
        private bool armed;
        private int deviceIndex;
        private readonly Func<int,IPAddress,byte[],IDisposable> pin;
        private readonly Func<int,IPAddress,int,IPAddress,byte[],IDisposable> pinDual;
        private readonly bool dual;
        private readonly bool probe;
        private readonly bool trial;
        private readonly object gate=new object();
        private volatile ITunCommand child;
        private IDisposable binding;
        private Timer watch;
        private int checking;
        private int releaseRechecks;
        private volatile bool abandoned;
        internal volatile string Phase="off", Device="", Detail="";
        internal bool Active {get{return Phase!="off";}}

        internal NativeTunLink(NativeEngine engine,bool dual,Func<bool> owner,Action changed)
            :this(engine,dual,false,owner,changed){}

        internal NativeTunLink(NativeEngine engine,bool dual,bool probe,Func<bool> owner,Action changed)
            :this(engine,dual,probe,false,owner,changed){}

        internal NativeTunLink(NativeEngine engine,bool dual,bool probe,bool trial,Func<bool> owner,Action changed)
            :this(engine.Port,owner,changed,()=>new NativeTunProcess(),engine.PinPhysical,
                (name,index)=>NativeTunProcess.Released(name,index,dual,probe),
                dual,(index,local,index6,local6,key)=>engine.PinPhysical(index,local,index6,local6,key,true,!probe))
        {
            if((probe||trial)&&!dual||probe&&trial)throw new ArgumentException("Invalid IPv6 test mode.");
            this.probe=probe;
            this.trial=trial;
#if ORBIT_TUN_BROKER
            if(!probe && NativeTunProcess.CanRequestElevation)
                request=token=>NativeTunProcess.CreateSession(dual,trial,token);
#endif
        }
        internal NativeTunLink(int port,Func<bool> owner,Action changed,Func<ITunCommand> launch,Func<int,IPAddress,byte[],IDisposable> pin,
            Func<string,int,bool> released,bool dual=false,Func<int,IPAddress,int,IPAddress,byte[],IDisposable> pinDual=null)
        {
            if(dual&&pinDual==null)throw new ArgumentNullException("pinDual");
            this.dual=dual;this.pinDual=pinDual;
            this.port=port;this.owner=owner;this.changed=changed;this.launch=launch;this.pin=pin;this.released=released;
        }
        private void Valid(Action verify,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(abandoned || !owner())throw new FormatException("内核状态已变化，TUN 操作已取消。");
            verify();
        }
        private static string Reason(string line)
        {
            switch(line){
                case "FAIL exit":return "未找到唯一、可核实的 IPv4 出口，或检测到网络冲突。";
                case "FAIL device":return "无法创建本次虚拟网卡，请核对权限、驱动和其他 VPN。";
                case "FAIL activate":return "网卡路由或 DNS 核对失败，已请求撤销本次更改。";
                case "FAIL cleanup":return "虚拟网卡清理未能完整核实，请检查 Windows 网络设置。";
                case "FAIL drift":return "物理网络、网卡或路由已变化，本次 TUN 已请求关闭。";
                case "FAIL timeout":return "控制连接超时，虚拟网卡已请求关闭。";
                case "FAIL cancel":return "TUN 操作已取消。";
                case "FAIL start":return "TUN 组件拒绝本次启动参数。";
                case "FAIL start format":return "TUN 启动消息格式无效。";
                case "FAIL start port":return "TUN 的本机转发端口无效。";
                case "FAIL start key":return "TUN 的会话认证值格式无效。";
                case "FAIL start relay":return "TUN 的本机转发会话无法初始化。";
                case "FAIL stack":return "无法启动 TUN 报文栈。";
                case "FAIL dns":return "无法核对 TUN 的 DNS 例外设置，已取消本次启动。";
                case "FAIL pipe":return "TUN 控制通道已断开。";
                case "FAIL command":return "TUN 组件拒绝本次控制命令。";
                case "FAIL read":return "TUN 网卡读取中断。";
                case "FAIL write":return "TUN 网卡写入中断。";
                case "FAIL trial":return "双栈验收达到时限，虚拟网卡已请求关闭。";
                default:return "无法核对虚拟网卡的运行状态，已请求关闭本次 TUN。";
            }
        }
        private string Expect(string prefix,int timeout,CancellationToken ct)
        {
            string line=child.Read(timeout,ct);
            if(line==null||!line.StartsWith(prefix,StringComparison.Ordinal))
                throw new FormatException(probe?"TUN "+prefix.Trim()+" 阶段："+Reason(line):Reason(line));
            return line.Substring(prefix.Length);
        }

        internal Task EnableAsync(Action verify,CancellationToken ct)
        {
            return EnableAsync(verify,null,ct);
        }
        internal Task EnableAsync(Action verify,Action verifyPinned,CancellationToken ct)
        {
            return Task.Run(delegate {
                lock(gate){
                    if(Active||abandoned||port<1024||port>65535)throw new FormatException("TUN 状态已变化。");
                    Valid(verify,ct);
                    Phase="starting"; Detail="";releaseRechecks=0;
                    var secret=new byte[32];
                    try{
                        using(var rng=RandomNumberGenerator.Create())rng.GetBytes(secret);
#if ORBIT_TUN_BROKER
                        child=request==null?launch():request(ct);
#else
                        child=launch();
#endif
                        Valid(verify,ct);
                        string mode=probe?" v6-probe":trial?" v6-trial":dual?" v6":"";
                        child.Send("ORBIT5 "+port.ToString(CultureInfo.InvariantCulture)+" "+BitConverter.ToString(secret).Replace("-","")+mode);
                        string[] exit=Expect("EXIT ",8000,ct).Split(' ');
                        IPAddress local;int index;
                        if(exit.Length!=(dual?4:2)||!Int32.TryParse(exit[0],NumberStyles.None,CultureInfo.InvariantCulture,out index)||
                            index<=0||index>0xffffff||!IPAddress.TryParse(exit[1],out local)||local.ToString()!=exit[1]||
                            IPAddress.IsLoopback(local)||NativeTunRoute.Reserved(local))throw new FormatException(Reason("FAIL exit"));
                        Valid(verify,ct);
                        int index6=0;
                        if(dual){
                            IPAddress local6=null;
                            if(!Int32.TryParse(exit[2],NumberStyles.None,CultureInfo.InvariantCulture,out index6)||
                                index6<0||index6>0xffffff||(index6==0?exit[3]!="-":
                                exit[3].IndexOf('%')>=0||exit[3].IndexOf('[')>=0||
                                !IPAddress.TryParse(exit[3],out local6)||NativeTunRoute.Reserved6(local6)))
                                throw new FormatException("无法核对 TUN 的 IPv6 物理出口。");
                            binding=pinDual(index,local,index6,local6,secret);
                        }else binding=pin(index,local,secret);
                        if(binding==null)throw new FormatException(Reason("FAIL exit"));
                        if(verifyPinned!=null)verifyPinned();
                        Valid(verify,ct);
                        armed=true;
                        var filtered=binding as INativeDnsBinding;
                        child.Send(!probe&&filtered!=null&&filtered.FilteredDns?"ARM DNS":"ARM");
                        var identity=Expect("READY ",24000,ct).Split(' ');
                        int adapter;
                        if(identity.Length!=2||!System.Text.RegularExpressions.Regex.IsMatch(identity[0],@"\AOrbit5-[0-9a-f]{8}\z")||
                            !Int32.TryParse(identity[1],NumberStyles.None,CultureInfo.InvariantCulture,out adapter)||
                            adapter<=0||adapter==index||adapter==index6)
                            throw new IOException();
                        deviceIndex=adapter;
                        Device=identity[0];
                        Valid(verify,ct);
                        child.Send("ACTIVATE");
                        if(Expect("ACTIVE",10000,ct)!="")throw new IOException();
                        Valid(verify,ct);
                        if(child.Exited)throw new IOException();
                        Phase="on";
                        watch=new Timer(CheckNow,null,2000,2500);
                    }catch(Exception e){
                        bool clean=Close();
                        Detail=!clean?Reason("FAIL cleanup"):e is FormatException?e.Message:"开启 TUN 失败，本次启动已取消。";
#if ORBIT_TUN_BROKER
                        if(clean && e is NativeTunAuthorizationException)throw;
#endif
                        throw new FormatException(Detail);
                    }finally{Array.Clear(secret,0,secret.Length);}
                }
            });
        }

        private void CheckNow(object state)
        {
            if(Interlocked.Exchange(ref checking,1)!=0)return;
            bool notify=false;
            try {
                lock(gate) {
                    if(Phase!="on"||abandoned||child==null)return;
                    try {
                        if(!owner())throw new IOException();
                        child.Send("PING");
                        if(Expect("PONG",3500,CancellationToken.None)!="")throw new IOException();
                    }catch(Exception e){
                        Detail=e is FormatException?e.Message:"TUN 组件已中断，请检查网络后再手动开启。";
                        if(!Close())Detail=Reason("FAIL cleanup");
                        notify=true;
                    }
                }
            } finally {Interlocked.Exchange(ref checking,0);}
            if(notify && !abandoned)changed();
        }

        private void Release(ITunCommand process)
        {
            if(process!=null)try{process.Dispose();}catch{}
            child=null;
            var previous=binding;binding=null;
            if(previous!=null)previous.Dispose();
            Phase="off";Device="";deviceIndex=0;armed=false;
        }
        // Do not drop the physical binding while the adapter may still be
        // active. Even a parent crash closes stdin and triggers device teardown.
        private bool Close()
        {
            var t=watch;watch=null;
            if(t!=null)t.Dispose();
            var process=child;
            bool on=Phase=="on",ack=!armed;
            Phase="closing";
            if(process==null){Release(null);return true;}
            try {
                if(!process.Exited)process.Send("STOP");
                process.End();
                if(on){
                    string response=process.Read(5000,CancellationToken.None);
                    ack=response=="STOPPED";
                    if(response!=null&&response.StartsWith("FAIL ",StringComparison.Ordinal))Detail=Reason(response);
                }
            }catch{try{process.End();}catch{}}
            bool done=false;
            // Cleanup in the worker has its own 8-second deadline. In the
            // pre-ACTIVE / failed-ack paths we have not yet waited for any
            // confirmation, so 4.5 seconds alone can abandon a healthy close.
            try{done=process.Wait(armed && !ack?9000:4500);}catch{}
            if(done && (ack || ConfirmGone())){Release(process);return true;}
            Phase="attention";Detail=Reason("FAIL cleanup");
            return false;
        }
        private bool ConfirmGone()
        {
            try{return released(Device,deviceIndex);}
            catch{return false;}
        }
        private bool CheckStopped()
        {
            var process=child;
            if(process!=null&&!process.Exited)return false;
            if(!ConfirmGone())return false;
            Release(process);
            return true;
        }
        internal Task DisableAsync(CancellationToken ct)
        {
            return Task.Run(delegate{
                lock(gate){
                    if(Phase=="off")return;
                    if(!(Phase=="attention"?CheckStopped():Close()))throw new FormatException(Reason("FAIL cleanup"));
                    Detail="";
                }
            });
        }
        internal async Task<bool> CheckAsync(bool otherProxy,CancellationToken ct)
        {
            // A late worker exit can become visible after the first wait.
            // Only retry the read-only verification. Never arm again, edit a
            // route, or drop the pinned egress while the driver might be up.
            if(Phase=="attention" && !abandoned && Volatile.Read(ref releaseRechecks)<3){
                return await Task.Run(delegate{
                    lock(gate){
                        if(Phase!="attention"||abandoned||ct.IsCancellationRequested||
                            releaseRechecks>=3||!owner())return false;
                        releaseRechecks++;
                        if(!CheckStopped())return false;
                        Detail="已复核临时网卡和路由，TUN 已关闭。";
                        return true;
                    }
                }).ConfigureAwait(false);
            }
            if(Phase!="on"||!otherProxy)return false;
            try{await DisableAsync(ct).ConfigureAwait(false);Detail="系统代理已变化，本次 TUN 已停止。";}
            catch{Detail=Reason("FAIL cleanup");}
            return true;
        }
        internal void Stop()
        {
            abandoned=true;
            lock(gate){
                if(Phase=="attention")CheckStopped();
                else if(Phase!="off")Close();
            }
        }
    }
}
#endif
