using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace EpicUA {
    enum ConnectionState164 { Healthy, Disabled, CoreMissing, BridgeMissing, RouteFailed, ExitUnknown, ExitRussia, CheckError, RetryRequested }
    enum EndpointState164 { NotTested, Connected, Timeout, Refused, Error, Invalid, DatagramNotTested }
    enum HealthRoute164 { Vpn, Direct, Proxy, Unknown }

    static class ConnectionJournal164 {
        static readonly HealthJournal164 journal = new HealthJournal164(Path.Combine(Settings.Dir,"connection-health.jsonl"), delegate { return DateTime.UtcNow; }, 1048576);
        public static void Record(VpnServer server, HealthRoute164 route, ConnectionState164 state, int latency = -1, EndpointState164 endpoint = EndpointState164.NotTested) {
            try { journal.Record(route != HealthRoute164.Vpn || server == null ? "" : server.Group == null ? server.Address : "group/" + server.Name, server == null ? 0 : server.Port, state, latency, endpoint, route); } catch { }
        }
        public static HealthRoute164 RouteForPort(int port) {
            try { return ParseRoute(File.ReadAllText(Path.Combine(Settings.Dir,"core","chain.json")),port); } catch { return HealthRoute164.Unknown; }
        }
        internal static HealthRoute164 ParseRoute(string config, int port) {
            string tag=port==10916?"code":port==10917?"probe":null;if(tag==null)return HealthRoute164.Unknown;
            try {
                var c=new JavaScriptSerializer().DeserializeObject(config) as Dictionary<string,object>;
                var routing=c["routing"] as Dictionary<string,object>;
                foreach(var item in (object[])routing["rules"]) {
                    var rule=item as Dictionary<string,object>;object inbound;
                    if(!rule.TryGetValue("inboundTag",out inbound) || !((object[])inbound).Any(x=>Convert.ToString(x)==tag))continue;
                    if(rule.Keys.Any(k=>k!="type"&&k!="inboundTag"&&k!="outboundTag"))return HealthRoute164.Unknown;
                    string target=Convert.ToString(rule["outboundTag"]);
                    return target=="vpn"?HealthRoute164.Vpn:target=="direct"?HealthRoute164.Direct:target=="ua"||target=="pay"?HealthRoute164.Proxy:HealthRoute164.Unknown;
                }
            }catch{}return HealthRoute164.Unknown;
        }
        public static EndpointState164 Probe(VpnServer server) {
            if (server != null && server.Group != null) return EndpointState164.NotTested;
            if (server == null || server.Port < 1 || server.Port > 65535 || string.IsNullOrWhiteSpace(server.Address)) return EndpointState164.Invalid;
            // A TCP failure says nothing about UDP-only protocols such as Hysteria2/TUIC.
            string protocol = server.Outbound == null ? "" : Convert.ToString(server.Outbound.ContainsKey("protocol") ? server.Outbound["protocol"] : "");
            if (protocol == "hysteria" || protocol == "hysteria2" || protocol == "tuic") return EndpointState164.DatagramNotTested;
            try {
                using (var client = new TcpClient()) {
                    var attempt = client.BeginConnect(server.Address,server.Port,null,null);
                    using (attempt.AsyncWaitHandle) { if (!attempt.AsyncWaitHandle.WaitOne(2500)) return EndpointState164.Timeout; }
                    client.EndConnect(attempt);return EndpointState164.Connected;
                }
            } catch (SocketException ex) { return ex.SocketErrorCode == SocketError.ConnectionRefused ? EndpointState164.Refused : EndpointState164.Error; }
            catch { return EndpointState164.Error; }
        }
        public static void AppendReport(StringBuilder report) { journal.AppendReport(report); }
    }

    // Bounded local journal. Raw server names, addresses, exception messages and traffic never enter it.
    sealed class HealthJournal164 {
        readonly string path, session = Guid.NewGuid().ToString("N").Substring(0,12);
        readonly Func<DateTime> clock;readonly int maxBytes;readonly object gate = new object();
        string lastServer = null;ConnectionState164 lastState;EndpointState164 lastEndpoint;HealthRoute164 lastRoute;
        DateTime lastWrite = DateTime.MinValue, outageStart = DateTime.MinValue;
        int failures;
        internal HealthJournal164(string file, Func<DateTime> utc, int limit) { path=file;clock=utc;maxBytes=limit; }
        internal static string ServerId(string address, int port) {
            if (string.IsNullOrEmpty(address)) return "none";
            using (var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(address.Trim().ToLowerInvariant()+":"+port))).Replace("-","").Substring(0,12).ToLowerInvariant();
        }
        static bool Failed(ConnectionState164 state) { return state==ConnectionState164.CoreMissing || state==ConnectionState164.BridgeMissing || state==ConnectionState164.RouteFailed || state==ConnectionState164.ExitRussia; }
        internal void Record(string address, int port, ConnectionState164 state, int latency, EndpointState164 endpoint, HealthRoute164 route = HealthRoute164.Vpn) {
            lock (gate) {
                DateTime now=clock();string id=route==HealthRoute164.Vpn?ServerId(address,port):"none";bool changed=id!=lastServer||route!=lastRoute;
                if (changed) { failures=0;outageStart=DateTime.MinValue; }
                if (Failed(state)) { failures++;if(outageStart==DateTime.MinValue)outageStart=now; }
                bool recovered=state==ConnectionState164.Healthy && outageStart!=DateTime.MinValue;
                long duration=outageStart==DateTime.MinValue?0:Math.Max(0,(long)(now-outageStart).TotalSeconds);
                bool write=changed || state!=lastState || endpoint!=lastEndpoint || recovered || state==ConnectionState164.RetryRequested ||
                    (now-lastWrite).TotalSeconds>=(Failed(state)?60:300);
                if(write) {
                    var record=new Dictionary<string,object>{{"schema",1},{"utc",now.ToString("o",CultureInfo.InvariantCulture)},
                        {"session",session},{"server",id},{"route",route.ToString()},{"state",state.ToString()},{"endpoint",endpoint.ToString()},
                        {"event",recovered?"recovered":changed?"server_observed":state==ConnectionState164.RetryRequested?"retry":"sample"},
                        {"latencyMs",Math.Max(-1,Math.Min(600000,latency))},{"failures",failures},{"outageSeconds",duration}};
                    Append(new JavaScriptSerializer().Serialize(record));lastWrite=now;
                }
                if(state==ConnectionState164.Healthy || state==ConnectionState164.Disabled) {failures=0;outageStart=DateTime.MinValue;}
                lastServer=id;lastState=state;lastEndpoint=endpoint;lastRoute=route;
            }
        }
        void Append(string line) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if(File.Exists(path) && new FileInfo(path).Length+Encoding.UTF8.GetByteCount(line)+2>maxBytes) {
                for(int i=3;i>=1;i--) {
                    string source=i==1?path:path+"."+(i-1),target=path+"."+i;
                    if(File.Exists(source)) { if(File.Exists(target))File.Delete(target);File.Move(source,target); }
                }
            }
            File.AppendAllText(path,line+"\n",new UTF8Encoding(false));
        }
        internal void AppendReport(StringBuilder report) {
            report.AppendLine();report.AppendLine("Connection health (local, endpoint identifiers hashed; TCP reachability is not a VPN authentication test)");
            lock(gate) {
                foreach(string file in new[]{path+".1",path}) {
                    if(!File.Exists(file))continue;
                    try {
                        using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                            long offset=Math.Max(0,stream.Length-65536);stream.Position=offset;
                            using(var reader=new StreamReader(stream,Encoding.UTF8)) {
                                if(offset>0)reader.ReadLine();string[] lines=reader.ReadToEnd().Split('\n');
                                foreach(string line in lines.Skip(Math.Max(0,lines.Length-100))) {
                                    string safe=SafeLine(line);if(safe!=null)report.AppendLine(safe);
                                }
                            }
                        }
                    }catch(IOException){report.AppendLine("[health journal unavailable]");}catch(UnauthorizedAccessException){report.AppendLine("[health journal inaccessible]");}
                }
            }
        }
        internal static string SafeLine(string line) {
            if(string.IsNullOrEmpty(line)||line.Length>2048)return null;
            try {
                var d=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(line);
                string server=Convert.ToString(d["server"]),state=Convert.ToString(d["state"]),endpoint=Convert.ToString(d["endpoint"]);
                DateTime utc;ConnectionState164 parsed;EndpointState164 ep;HealthRoute164 route;
                if(!Regex.IsMatch(server,@"\A(?:[0-9a-f]{12}|none)\z")||!Enum.TryParse(state,out parsed)||!Enum.IsDefined(typeof(ConnectionState164),parsed)||
                    !Enum.TryParse(endpoint,out ep)||!Enum.IsDefined(typeof(EndpointState164),ep)||!Enum.TryParse(Convert.ToString(d["route"]),out route)||!Enum.IsDefined(typeof(HealthRoute164),route)||!DateTime.TryParse(Convert.ToString(d["utc"]),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out utc))return null;
                return utc.ToUniversalTime().ToString("o")+" | server="+server+" | route="+route+" | "+parsed+" | endpoint="+ep+
                    " | failures="+Math.Max(0,Convert.ToInt32(d["failures"]))+" | outageSeconds="+Math.Max(0,Convert.ToInt64(d["outageSeconds"]));
            }catch{return null;}
        }
    }
}
