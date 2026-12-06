// Small host for the installed ProxyBridge 4.3 engine. No game hooks or TLS interception.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace EpicUA.LiveBridge {
    sealed class Native {
        static readonly string Library=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ProxyBridgeCore.dll");
        [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryEx(string p,IntPtr f,uint flags);
        [DllImport("kernel32",CharSet=CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h,string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate uint AddProxyFn(int type,IntPtr host,ushort port,IntPtr user,IntPtr pass,int domains);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate uint AddRuleFn(IntPtr proc,IntPtr hosts,IntPtr ports,IntPtr domains,int protocol,int action,uint cfg,int localhost);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int RuleFn(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int SimpleFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void LogFn(IntPtr line);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void SetLogFn(LogFn callback);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate uint FlowsFn(IntPtr buffer,uint max);
        [StructLayout(LayoutKind.Sequential)] public struct Flow {
            public ulong Id; public uint Pid,Proxy,Rule,Age; public ulong Sent,Received;
            public ushort Port; public byte Udp,Ipv6;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=16)] public byte[] Address;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=40)] public byte[] Name;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=64)] public byte[] Host;
        }
        readonly IntPtr module;
        public readonly AddProxyFn AddProxy; public readonly AddRuleFn AddRule;
        public readonly RuleFn Enable,Disable; public readonly SimpleFn Start,Stop; public readonly FlowsFn Flows;
        readonly LogFn callback;
        public Native() {
            if(!File.Exists(Library)) throw new IOException("Bundled ProxyBridge engine is missing.");
            if(FileVersionInfo.GetVersionInfo(Library).FileVersion!="4.3.0")throw new IOException("Live capture requires the compatible ProxyBridge4.3.0 engine.");
            module=LoadLibraryEx(Library,IntPtr.Zero,0x100|0x800); // DLL directory + System32, never current directory.
            if(module==IntPtr.Zero) throw new IOException("Cannot load bundled ProxyBridge engine: "+Marshal.GetLastWin32Error());
            AddProxy=Get<AddProxyFn>("AddProxyConfig"); AddRule=Get<AddRuleFn>("AddRule");
            Enable=Get<RuleFn>("EnableRule"); Disable=Get<RuleFn>("DisableRule");
            Start=Get<SimpleFn>("Start"); Stop=Get<SimpleFn>("Stop"); Flows=Get<FlowsFn>("GetFlows");
            callback=delegate(IntPtr p) { try { Program.Log(Marshal.PtrToStringAnsi(p)); } catch {} };
            Get<SetLogFn>("SetLogCallback")(callback);
            if(Marshal.SizeOf(typeof(Flow))!=168) throw new IOException("Unexpected native flow ABI.");
        }
        T Get<T>(string n) where T:class { var p=GetProcAddress(module,"ProxyBridge_"+n); if(p==IntPtr.Zero) throw new IOException("Engine export missing: "+n); return Marshal.GetDelegateForFunctionPointer(p,typeof(T)) as T; }
        sealed class Utf8:IDisposable {
            public readonly IntPtr P;
            public Utf8(string s) { var b=Encoding.UTF8.GetBytes((s??"")+"\0"); P=Marshal.AllocHGlobal(b.Length); Marshal.Copy(b,0,P,b.Length); }
            public void Dispose() { Marshal.FreeHGlobal(P); }
        }
        public uint Proxy(Dictionary<string,object> c) {
            string type=Wire.Text(c,"Type").ToLowerInvariant(); if(type!="socks5" && type!="http") throw new IOException("Unsupported proxy type.");
            using(var h=new Utf8(Wire.Text(c,"Host"))) using(var u=new Utf8(Wire.Text(c,"Username"))) using(var p=new Utf8(Wire.Text(c,"Password")))
                return AddProxy(type=="socks5"?1:0,h.P,Convert.ToUInt16(c["Port"]),u.P,p.P,Wire.Flag(c,"SendDomainToProxy",true)?1:0);
        }
        public uint Rule(Dictionary<string,object> r,uint cfg,bool localhost) {
            string proto=Wire.Text(r,"Protocol"), action=Wire.Text(r,"Action");
            int pr=proto=="TCP"?0:proto=="UDP"?1:proto=="BOTH"?2:-1;
            int ac=action=="PROXY"?0:action=="DIRECT"?1:action=="BLOCK"?2:-1;
            if(pr<0||ac<0) throw new IOException("Invalid rule protocol/action.");
            using(var p=new Utf8(Wire.Text(r,"ProcessName","*"))) using(var h=new Utf8(Wire.Text(r,"TargetHosts","*")))
            using(var po=new Utf8(Wire.Text(r,"TargetPorts","*"))) using(var d=new Utf8(Wire.Text(r,"TargetDomains","*")))
                return AddRule(p.P,h.P,po.P,d.P,pr,ac,cfg,Wire.Flag(r,"LocalhostViaProxy",localhost)?1:0);
        }
        public int Pending(HashSet<uint> rules) {
            int size=Marshal.SizeOf(typeof(Flow)); IntPtr p=Marshal.AllocHGlobal(size*400);
            try { uint n=Flows(p,400); if(n>400) throw new IOException("Invalid engine flow count."); int count=0;
                for(int i=0;i<n;i++) {var f=(Flow)Marshal.PtrToStructure(IntPtr.Add(p,size*i),typeof(Flow));if(rules.Contains(f.Rule))count++;} return count;
            } finally {Marshal.FreeHGlobal(p);}
        }
    }
    public sealed class CaptureState {
        public bool Enabled {get;private set;} public long Revision {get;private set;}
        public bool Consistent {get;private set;}
        readonly uint[] rules; readonly Func<uint,bool,int> set;
        public CaptureState(uint[] ids,bool enabled,Func<uint,bool,int> setter) { rules=ids;Enabled=enabled;Consistent=true;set=setter; }
        public void ConfigurationChanged() {Revision++;}
        public void Apply(bool enabled,long expected) {
            if(!Consistent) throw new IOException("Native state requires repair.");
            if(expected!=Revision) throw new IOException("Stale control revision.");
            if(enabled==Enabled)return;
            var done=new List<uint>();
            try {foreach(uint id in rules) {if(set(id,enabled)==0)throw new IOException("Native rule change failed.");done.Add(id);} Enabled=enabled;Revision++;}
            catch {foreach(uint id in done)if(set(id,Enabled)==0)Consistent=false; throw;}
        }
    }
    static class Program {
        static readonly System.Collections.Concurrent.BlockingCollection<string> logs=new System.Collections.Concurrent.BlockingCollection<string>(512);
        public static void Log(string s) { if(s!=null) logs.TryAdd(s); }
        static int Main(string[] args) {
            if(args.Contains("--version")){Console.WriteLine("EpicUA live-rule host 1.62 / bundled ProxyBridge engine");return 0;}
            if(args.Contains("--dependency-check")){try{new Native();Console.WriteLine("PASS: bundled native exports/ABI; capture NOT started.");return 0;}catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}}
            Native engine=null;
            try {
                int ix=Array.IndexOf(args,"--profile"); if(ix<0||ix+1>=args.Length) throw new IOException("Expected --profile.");
                string file=Path.GetFullPath(args[ix+1]); if(new FileInfo(file).Length>1048576)throw new IOException("Profile too large.");
                string raw=File.ReadAllText(file); string fingerprint=Wire.Fingerprint(raw);
                var profile=Wire.Json.Deserialize<Dictionary<string,object>>(raw);
                var configs=((IEnumerable)profile["ProxyConfigs"]).Cast<Dictionary<string,object>>().ToArray();
                var rules=((IEnumerable)profile["ProxyRules"]).Cast<Dictionary<string,object>>().ToArray();
                if(configs.Length>32||rules.Length==0||rules.Length>256)throw new IOException("Profile limits exceeded.");
                bool domainLogin=Wire.Flag(profile,"GenshinDomainLogin");
                if(domainLogin&&Wire.Flag(profile,"GenshinAutoLogin"))throw new IOException("Domain filtering cannot use the login observer.");
                var marked=rules.Where(r=>Wire.Flag(r,"GenshinLoginRule")).ToArray();
                foreach(var r in marked) {
                    bool tcp=Wire.Text(r,"Protocol")=="TCP"&&Wire.Text(r,"TargetPorts")== (domainLogin ? "443" : "80;443")&&Wire.Text(r,"Action")=="PROXY";
                    bool udp=!domainLogin&&Wire.Text(r,"Protocol")=="UDP"&&Wire.Text(r,"TargetPorts")=="443"&&Wire.Text(r,"Action")=="BLOCK";
                    if((!tcp&&!udp)||Wire.Text(r,"TargetHosts")!="*"||Convert.ToInt32(r["ProxyConfigId"])!=15) throw new IOException("Invalid login rule group.");
                    foreach(string process in Wire.Text(r,"ProcessName").Split(';')) {
                        string name=Path.GetFileName(process.Trim());
                        if(!name.Equals("GenshinImpact.exe",StringComparison.OrdinalIgnoreCase)&&!name.Equals("ZFGameBrowser.exe",StringComparison.OrdinalIgnoreCase))throw new IOException("Login group contains an unrelated process.");
                    }
                }
                if(marked.Length>0 && (marked.Select(r=>Wire.Flag(r,"IsEnabled",true)).Distinct().Count()!=1 || !marked.Any(r=>Wire.Text(r,"Protocol")=="TCP") || (!domainLogin&&!marked.Any(r=>Wire.Text(r,"Protocol")=="UDP"))))throw new IOException("Incomplete login rule group.");
                Func<string,string[]> members=protocol=>marked.Where(r=>Wire.Text(r,"Protocol")==protocol).SelectMany(r=>Wire.Text(r,"ProcessName").Split(';')).Select(p=>p.Trim().ToLowerInvariant()).OrderBy(p=>p,StringComparer.Ordinal).ToArray();
                if(!domainLogin&&!members("TCP").SequenceEqual(members("UDP")))throw new IOException("Login TCP/UDP members differ.");
                if(marked.Length>0&&!configs.Any(c=>Convert.ToInt32(c["Id"])==15&&Wire.Text(c,"Type")=="socks5"&&Wire.Text(c,"Host")=="127.0.0.1"&&Wire.Text(c,"Port")=="10925"))throw new IOException("Login proxy must be the prepared local lane.");
                Task.Factory.StartNew(delegate {foreach(string line in logs.GetConsumingEnumerable())try {Console.WriteLine(line);}catch{}},TaskCreationOptions.LongRunning);
                engine=new Native(); var ids=new Dictionary<int,uint>();var loginIds=new HashSet<uint>();
                foreach(var c in configs) {int id=Convert.ToInt32(c["Id"]);uint native=engine.Proxy(c);if(native==0||ids.ContainsKey(id))throw new IOException("Cannot register proxy configuration.");ids.Add(id,native);}
                foreach(var r in rules) {
                    uint cfg=0;int id=Convert.ToInt32(r["ProxyConfigId"]);
                    if(Wire.Text(r,"Action")=="PROXY"&&!ids.TryGetValue(id,out cfg))throw new IOException("Missing rule proxy.");
                    uint rid=engine.Rule(r,cfg,Wire.Flag(profile,"LocalhostViaProxy"));if(rid==0)throw new IOException("Cannot register capture rule.");
                    if(!Wire.Flag(r,"IsEnabled",true)&&engine.Disable(rid)==0)throw new IOException("Cannot disable initial rule.");
                    if(Wire.Flag(r,"GenshinLoginRule"))loginIds.Add(rid);
                }
                if(args.Contains("--native-check")) {
                    foreach(uint id in loginIds)if(engine.Disable(id)==0||engine.Enable(id)==0)throw new IOException("Native rule test failed.");
                    Console.WriteLine("PASS: native ABI, profile registration and enable/disable; packet capture was NOT started.");return 0;
                }
                if(engine.Start()==0)throw new IOException("ProxyBridge engine failed to start.");
                var state=new CaptureState(loginIds.ToArray(),marked.Length>0&&Wire.Flag(marked[0],"IsEnabled",true),(id,on)=>on?engine.Enable(id):engine.Disable(id));
                object gate=new object();bool automatic=Wire.Flag(profile,"GenshinAutoLogin");
                var observer=domainLogin ? null : new EpicUA.LoginObserver161();string phase=domainLogin?"Домены входа":"Вручную",autoError="";
                Action persist=delegate {
                    foreach(var rule in marked)rule["IsEnabled"]=state.Enabled;
                    if(!domainLogin)profile["GenshinAutoLogin"]=automatic;
                    string temp=file+".live-"+Guid.NewGuid().ToString("N");
                    try {File.WriteAllText(temp,Wire.Json.Serialize(profile),new UTF8Encoding(false));File.Replace(temp,file,null);}
                    finally {try{if(File.Exists(temp))File.Delete(temp);}catch{}}
                };
                Action<bool> change=delegate(bool on) {
                    bool previous=state.Enabled;
                    try {state.Apply(on,state.Revision);persist();}
                    catch {try{state.Apply(previous,state.Revision);}catch{}throw;}
                };
                if(!domainLogin)Task.Factory.StartNew(delegate {
                    while(true) {
                        lock(gate)if(automatic)try {
                            observer.Poll();phase=observer.Signals.Phase;
                            if(observer.Signals.Capture!=state.Enabled){change(observer.Signals.Capture);Log("Login capture "+(state.Enabled?"ON":"OFF")+"; existing connections preserved.");}
                            autoError="";
                        } catch {autoError="Не удалось обновить автовход; перезапуск не выполнялся.";}
                        Thread.Sleep(500);
                    }
                },TaskCreationOptions.LongRunning);
                int pid=Process.GetCurrentProcess().Id;string pipeName="EpicUALogin161_"+pid;
                Log("Live capture ready; protocol=161; marked rules="+marked.Length);
                var security=new PipeSecurity();security.SetAccessRuleProtection(true,false);
                security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
                while(true) using(var pipe=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Message,PipeOptions.Asynchronous,8192,8192,security)) {
                    pipe.WaitForConnection();
                    try {
                        var request=Wire.Json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Wire.ReadMessage(pipe,1500)));
                        Dictionary<string,object> result;
                        lock(gate) {
                        string error=null; string verb=Wire.Text(request,"verb");
                        try {
                            if(Wire.Text(request,"profile")!=fingerprint)throw new IOException("Profile fingerprint mismatch.");
                            if(verb=="configure") {
                                if(marked.Length==0)throw new IOException("No login rule group.");
                                if(domainLogin&&Wire.Flag(request,"automatic"))throw new IOException("Automatic observation is disabled for this profile.");
                                if(Convert.ToInt64(request["revision"])!=state.Revision)throw new IOException("Stale control revision.");
                                bool oldAuto=automatic;long oldRevision=state.Revision;
                                try {
                                    automatic=Wire.Flag(request,"automatic");
                                    if(automatic&&!oldAuto)observer=new EpicUA.LoginObserver161();
                                    if(automatic)observer.Poll();
                                    change(automatic?observer.Signals.Capture:Wire.Flag(request,"enabled"));
                                    if(oldAuto!=automatic&&oldRevision==state.Revision)state.ConfigurationChanged();
                                    phase=automatic?observer.Signals.Phase:domainLogin?"Домены входа":"Вручную";
                                } catch {automatic=oldAuto;throw;}
                            }
                            else if(verb!="status")throw new IOException("Unknown control operation.");
                        } catch(Exception ex) {error=ex.Message;}
                        result=new Dictionary<string,object>{{"protocol",161},{"pid",pid},{"profile",fingerprint},{"revision",state.Revision},{"enabled",state.Enabled},{"automatic",automatic},{"phase",phase},{"autoError",autoError},{"consistent",state.Consistent},{"pending",engine.Pending(loginIds)},{"error",error}};
                        }
                        byte[] response=Encoding.UTF8.GetBytes(Wire.Json.Serialize(result));
                        Wire.WriteMessage(pipe,response,1500);
                    } catch(Exception ex) {Log("Login control: "+ex.GetType().Name);}
                }
            } catch(Exception ex) {Console.Error.WriteLine("Live bridge error: "+ex.Message);if(engine!=null)try{engine.Stop();}catch{}return 1;}
        }
    }
}
