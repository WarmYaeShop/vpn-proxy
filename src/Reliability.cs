using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Net.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace EpicUA {
    class LaneCheck {
        public string Name, Host, Detail;
        public int Port;
        public bool Enabled, Trace, Ok;
        public DateTime Checked;
    }
    static class LaneDiagnostics {
        public static LaneCheck[] Plan(Settings s) {
            string[] names={"Epic: оплата","Genshin: веб-вход и капча","YouTube","Discord","Telegram","VS Code","Chrome","Epic и Google в Chrome","Roblox","ChatGPT"};
            bool[] active={s.EpicOn,s.GenshinCaptureEnabled,s.VpnYouTube,s.VpnDiscord,s.VpnTelegram,s.VpnCode,s.VpnChrome,s.VpnChromeEpic,s.VpnRoblox,s.VpnChatGpt};
            int[] ports={Core.Port,Core.LoginPort,Core.YtPort,Core.DcPort,Core.TgPort,Core.CodePort,Core.ChromePort,Core.ChromePort,Core.RobloxPort,Core.ChatGptPort};
            var result=new List<LaneCheck>();
            for(int i=0;i<names.Length;i++) {
                bool global=s.VpnAll;
                bool trace=global || (i!=0&&i!=1&&i!=2&&i!=7);
                string host=trace?"www.cloudflare.com":i==1?"passport-api-sg.hoyoverse.com":i==2?"www.youtube.com":i==7?"store.epicgames.com":"payment-website-pci.ol.epicgames.com";
                result.Add(new LaneCheck{Name=names[i],Enabled=active[i]||global,Port=global?Core.AllPort:ports[i],Host=host,Trace=trace,Detail="Не проверено"});
            }
            return result.ToArray();
        }
        static byte[] Read(Stream s,int n) { var b=new byte[n];int offset=0;while(offset<n){int r=s.Read(b,offset,n-offset);if(r==0)throw new IOException("Соединение закрыто");offset+=r;}return b; }
        public static LaneCheck Probe(LaneCheck lane) {
            lane.Checked=DateTime.Now;
            if(!lane.Enabled){lane.Detail="Выключено";return lane;}
            try {
                using(var tcp=new TcpClient()) {
                    var connect=tcp.BeginConnect("127.0.0.1",lane.Port,null,null);
                    using(connect.AsyncWaitHandle) { if(!connect.AsyncWaitHandle.WaitOne(2500))throw new IOException("Вход не отвечает"); }
                    tcp.EndConnect(connect);tcp.ReceiveTimeout=6000;tcp.SendTimeout=6000;
                    var stream=tcp.GetStream();stream.Write(new byte[]{5,1,0},0,3);var hello=Read(stream,2);if(hello[0]!=5||hello[1]!=0)throw new IOException("Ошибка SOCKS");
                    byte[] host=Encoding.ASCII.GetBytes(lane.Host);var request=new List<byte>{5,1,0,3,(byte)host.Length};request.AddRange(host);request.Add(1);request.Add(187);stream.Write(request.ToArray(),0,request.Count);
                    var response=Read(stream,4);if(response[1]!=0)throw new IOException("Сервер не открыл соединение");int len=response[3]==1?4:response[3]==4?16:response[3]==3?Read(stream,1)[0]:throwBad();Read(stream,len+2);
                    using(var tls=new SslStream(stream,false)) {
                        tls.ReadTimeout=6000;tls.WriteTimeout=6000;tls.AuthenticateAsClient(lane.Host, null, System.Security.Authentication.SslProtocols.Tls12, false);
                        string path=lane.Trace?"/cdn-cgi/trace":"/";
                        byte[] http=Encoding.ASCII.GetBytes("GET "+path+" HTTP/1.1\r\nHost: "+lane.Host+"\r\nConnection: close\r\nUser-Agent: VPNProxy-Check\r\n\r\n");tls.Write(http,0,http.Length);
                        var body=new StringBuilder();var buffer=new byte[4096];var watch=Stopwatch.StartNew();
                        while(body.Length<16384&&watch.ElapsedMilliseconds<10000){int n=tls.Read(buffer,0,buffer.Length);if(n==0)break;body.Append(Encoding.UTF8.GetString(buffer,0,n));if(!lane.Trace&&body.ToString().Contains("\r\n\r\n"))break;if(lane.Trace&&Regex.IsMatch(body.ToString(),@"(?m)^loc=[A-Z]{2}\r?$"))break;}
                        string text=body.ToString();if(!text.StartsWith("HTTP/"))throw new IOException("Нет ответа HTTPS");
                        string status=text.Split('\n')[0].Trim();
                        if(lane.Trace){var ip=Regex.Match(text,@"(?m)^ip=([^\r\n]+)");var country=Regex.Match(text,@"(?m)^loc=([A-Z]{2})");if(!ip.Success||!country.Success)throw new IOException("Не удалось проверить выходной IP");lane.Detail=country.Groups[1].Value+" · "+ip.Groups[1].Value;lane.Ok=country.Groups[1].Value!="RU";if(!lane.Ok)lane.Detail="Выход RU · "+ip.Groups[1].Value;}
                        else {lane.Ok=true;lane.Detail="HTTPS доступен · "+status+" (выборочный маршрут)";}
                    }
                }
            } catch(Exception ex){lane.Ok=false;lane.Detail="Нет подтверждения: "+ex.Message;}
            return lane;
        }
        static int throwBad(){throw new IOException("Некорректный SOCKS-ответ");}
    }
    static class LocalRollback {
        public static string CandidatePath { get { return Path.Combine(Settings.Dir,"rollback","VPNProxy.exe"); } }
        public static string Validate(string path,string currentVersion) {
            if(!File.Exists(path)||!File.Exists(path+".sig"))throw new IOException("Нет подписанного предыдущего патча");
            var bytes=File.ReadAllBytes(path);var signature=Convert.FromBase64String(File.ReadAllText(path+".sig"));
            if(!Updater.Verify(bytes,signature))throw new IOException("Подпись бэкапа не прошла проверку");
            var version=System.Reflection.AssemblyName.GetAssemblyName(path).Version;
            var parsed = new Version(currentVersion);
            var current = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
            if(version>=current)throw new IOException("Бэкап не является предыдущей версией");
            return version.ToString(version.Revision > 0 ? 4 : version.Build > 0 ? 3 : 2);
        }
        public static string Prepare(int pid,string currentExe) {
            Validate(CandidatePath,Updater.Version);
            string helper=Path.Combine(Settings.Dir,"rollback","restore.ps1");
            string target=Path.GetFullPath(currentExe);
            if(!string.Equals(target,Path.Combine(Settings.Dir,"VPNProxy.exe"),StringComparison.OrdinalIgnoreCase))throw new IOException("Откат доступен только установленной программе");
            string hash;using(var sha=System.Security.Cryptography.SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(CandidatePath))).Replace("-","");
            Func<string,string> quote=x=>"'"+x.Replace("'","''")+"'";
            string script="$ErrorActionPreference='Stop'\r\n$target="+quote(target)+"\r\n$source="+quote(CandidatePath)+"\r\ntry {\r\n"+
                "$p=Get-Process -Id "+pid+" -ErrorAction SilentlyContinue\r\nif($p -and $p.Path -ne $target){throw 'Unexpected process'}\r\nif($p -and -not $p.WaitForExit(20000)){throw 'Application did not close'}\r\n"+
                "if((Get-FileHash -LiteralPath $source).Hash -ne '"+hash+"'){throw 'Backup changed'}\r\n"+
                "$staged=$target+'.rollback-ready'\r\nCopy-Item -LiteralPath $source -Destination $staged -Force\r\n[IO.File]::Replace($staged,$target,($target+'.before-rollback'),$true)\r\n"+
                "Start-Process -FilePath $target -WorkingDirectory (Split-Path $target) -WindowStyle Hidden\r\n"+
                "'Restored signed previous version' | Set-Content -LiteralPath "+quote(Path.Combine(Settings.Dir,"rollback","result.txt"))+"\r\n} catch { $_.Exception.Message | Set-Content -LiteralPath "+quote(Path.Combine(Settings.Dir,"rollback","result.txt"))+"; if(-not(Get-Process VPNProxy -ErrorAction SilentlyContinue)){Start-Process -FilePath $target -WindowStyle Hidden}; exit 1 }\r\n";
            File.WriteAllText(helper,script,new UTF8Encoding(true));return helper;
        }
    }
}
