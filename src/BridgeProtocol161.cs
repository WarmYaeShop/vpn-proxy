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
    public static class Wire {
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 1048576 };
        public static string Text(IDictionary<string,object> d, string k, string fallback = "") { object v; return d.TryGetValue(k,out v) && v != null ? Convert.ToString(v) : fallback; }
        public static bool Flag(IDictionary<string,object> d, string k, bool fallback = false) { object v; return d.TryGetValue(k,out v) ? Convert.ToBoolean(v) : fallback; }
        public static string Hash(string s) { using(var h=SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-",""); }
        public static object Canonical(object o) {
            var d=o as IDictionary<string,object>;
            if(d!=null) return new SortedDictionary<string,object>(d.ToDictionary(x=>x.Key,x=>Canonical(x.Value)),StringComparer.Ordinal);
            var a=o as IEnumerable;
            if(a!=null && !(o is string)) return a.Cast<object>().Select(Canonical).ToArray();
            return o;
        }
        public static string Fingerprint(string profile) {
            var d=Json.Deserialize<Dictionary<string,object>>(profile);
            d.Remove("GenshinAutoLogin");
            foreach(var o in (IEnumerable)d["ProxyRules"]) {
                var r=(Dictionary<string,object>)o;
                if(Flag(r,"GenshinLoginRule")) r["IsEnabled"]=false;
            }
            return Hash(Json.Serialize(Canonical(d)));
        }
        public static byte[] ReadMessage(PipeStream pipe, int timeout) {
            using(var m=new MemoryStream()) {
                do {
                    byte[] b=new byte[2048]; var read=pipe.ReadAsync(b,0,b.Length);
                    if(!read.Wait(timeout))throw new IOException("Control read timeout.");
                    int n=read.GetAwaiter().GetResult(); if(n==0) throw new IOException("Control disconnected.");
                    m.Write(b,0,n); if(m.Length>8192) throw new IOException("Control message too large.");
                } while(!pipe.IsMessageComplete);
                return m.ToArray();
            }
        }
        public static void WriteMessage(PipeStream pipe,byte[] bytes,int timeout) {
            var write=pipe.WriteAsync(bytes,0,bytes.Length);
            if(!write.Wait(timeout))throw new IOException("Control write timeout.");
            write.GetAwaiter().GetResult();
        }
    }
}
