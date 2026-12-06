using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using EpicUA.LiveBridge;

namespace EpicUA {
    static class LoginBridge161 {
        public static string HostPath {get{return Path.Combine(Settings.Dir,"bridge162","ProxyBridge_CLI.exe");}}
        public static void EnsureHost() {
            BundledBridge162.Ensure(Settings.Dir);
            using(var resource=typeof(LoginBridge161).Assembly.GetManifestResourceStream("VPNProxy.LiveBridge")) {
                if(resource==null)throw new IOException("Модуль управления входом отсутствует в сборке.");
                using(var m=new MemoryStream()) {resource.CopyTo(m);byte[] bytes=m.ToArray();
                    if(File.Exists(HostPath)&&File.ReadAllBytes(HostPath).SequenceEqual(bytes))return;
                    Directory.CreateDirectory(Path.GetDirectoryName(HostPath));string temp=HostPath+".new";
                    File.WriteAllBytes(temp,bytes);if(File.Exists(HostPath))File.Replace(temp,HostPath,null);else File.Move(temp,HostPath);
                }
            }
        }
        public static void CheckDependencies() {
            using(var p=Process.Start(new ProcessStartInfo(HostPath,"--dependency-check") {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(HostPath),RedirectStandardOutput=true,RedirectStandardError=true})) {
                if(!p.WaitForExit(5000)){try{p.Kill();}catch{}throw new IOException("Проверка сетевого модуля не завершилась. Рабочие соединения сохранены.");}
                if(p.ExitCode!=0)throw new IOException("Не удалось загрузить встроенный сетевой модуль: "+p.StandardError.ReadToEnd());
            }
        }
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
        public static Dictionary<string,object> Request(string profile,string verb,bool enabled,long revision,bool automatic=false) {
            var hosts=Process.GetProcessesByName("ProxyBridge_CLI");Process host=null;
            try {
                foreach(var p in hosts) {try {if(string.Equals(p.MainModule.FileName,HostPath,StringComparison.OrdinalIgnoreCase)){if(host!=null)throw new IOException("Несколько процессов перехвата.");host=p;}}catch(System.ComponentModel.Win32Exception){} }
                if(host==null)throw new IOException("Для этого переключения нужен новый модуль перехвата. Перезапуск не выполнялся.");
                using(var pipe=new NamedPipeClientStream(".","EpicUALogin161_"+host.Id,PipeDirection.InOut,PipeOptions.Asynchronous)) {
                    pipe.Connect(1200);pipe.ReadMode=PipeTransmissionMode.Message;
                    uint serverPid;if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out serverPid)||serverPid!=(uint)host.Id)throw new IOException("Не совпал процесс управления.");
                    string fingerprint=Wire.Fingerprint(profile);
                    byte[] b=Encoding.UTF8.GetBytes(Wire.Json.Serialize(new Dictionary<string,object>{{"verb",verb},{"profile",fingerprint},{"enabled",enabled},{"revision",revision},{"automatic",automatic}}));
                    Wire.WriteMessage(pipe,b,1500);
                    var result=Wire.Json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Wire.ReadMessage(pipe,2000)));
                    if(Convert.ToInt32(result["protocol"])!=161||Convert.ToInt32(result["pid"])!=host.Id||Wire.Text(result,"profile")!=fingerprint)throw new IOException("Неверный ответ модуля управления.");
                    if(!Wire.Flag(result,"consistent"))throw new IOException("Правила входа требуют проверки.");
                    if(Wire.Text(result,"error").Length>0)throw new IOException(Wire.Text(result,"error"));
                    return result;
                }
            } finally {foreach(var p in hosts)p.Dispose();}
        }
        public static Dictionary<string,object> Configure(bool automatic,bool enabled) {
            string profile=File.ReadAllText(Bridge.ProfilePath);
            var status=Request(profile,"status",false,0);
            try {return Request(profile,"configure",enabled,Convert.ToInt64(status["revision"]),automatic);}
            catch {
                var actual=Request(profile,"status",false,0);
                if(Wire.Flag(actual,"automatic")!=automatic || (!automatic && Wire.Flag(actual,"enabled")!=enabled))throw;
                return actual;
            }
        }
    }
    partial class MainForm {
        bool loginBusy161, closeAfterLogin161;
        const string DomainLoginTip = "Через выбранный VPN идут HTTPS-запросы входа HoYoverse и капчи. Обычные игровые соединения используют свои маршруты.";
        void InitializeLogin161() {
            laneTips.SetToolTip(genVpnSwitch, DomainLoginTip);
#if !PREVIEW
            Shown+=async delegate {
                if(s.ChainVer==Updater.Version&&Core.Running&&Bridge.Running&&!s.VpnAll) {
                    try {
                        var status=await Task.Run(()=>LoginBridge161.Request(File.ReadAllText(Bridge.ProfilePath),"status",false,0));
                        if(!shuttingDown&&Wire.Flag(status,"enabled")!=s.VpnGenshin)
                            await LoginPreference161(s.VpnGenshin);
                    } catch(Exception ex) { NetMon.Note("Проверка режима входа: "+ex.Message); }
                }
            };
            FormClosing+=delegate(object sender,FormClosingEventArgs e){if(loginBusy161){e.Cancel=true;closeAfterLogin161=true;}};
#endif
        }
        async Task LoginPreference161(bool enabled) {
            if(loginBusy161||networkBusy||shuttingDown||!await networkGate.WaitAsync(0)){if(!shuttingDown)UpdateVpnUi();return;}
            loginBusy161=true;
            bool previous=s.VpnGenshin,oldHostActive=previous;
            Dictionary<string,object> oldConfig=null;bool coreChanged=false,hostRequested=false;
            Exception failure=null;
            try {
            try {
                if(s.VpnAll)throw new IOException("Сначала выключи VPN для всего ПК.");
                if(s.ChainVer!=Updater.Version)throw new IOException("Дождись применения обновления программы.");
                if(!HasServers()||!Core.Running||!Bridge.Running)throw new IOException("Сначала включи VPN. Автоперезапуск не выполнялся.");
                if(s.CustomRules.Any(r=>Path.GetFileName(r.Path).Equals("GenshinImpact.exe",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(r.Path).Equals("ZFGameBrowser.exe",StringComparison.OrdinalIgnoreCase)))throw new IOException("Для Genshin задано отдельное пользовательское правило; сначала убери его.");
                var before=await Task.Run(()=>LoginBridge161.Request(File.ReadAllText(Bridge.ProfilePath),"status",false,0));
                oldHostActive=Wire.Flag(before,"enabled");
                oldConfig=(Dictionary<string,object>)Json.Parse(File.ReadAllText(Path.Combine(Core.Dir,"chain.json")));
                s.VpnGenshin=enabled;
                var cfg=s.Snapshot();var desired=Core.CreateConfig(cfg,SelectedServer());
                string err=await Task.Run(()=>HotRouting.Apply(desired));if(err!=null)throw new IOException(err);coreChanged=true;
                hostRequested=true;await Task.Run(()=>LoginBridge161.Configure(false,enabled));
                s.Save();networkRevision++;laneTips.SetToolTip(genVpnSwitch,DomainLoginTip);
                NetMon.Note("Genshin: домены входа через VPN "+(enabled?"включены":"выключены"));
            } catch(Exception ex) {failure=ex;}
            if(failure!=null) {
                s.VpnGenshin=previous;
                bool restored=true;
                if(hostRequested)try {await Task.Run(()=>LoginBridge161.Configure(false,oldHostActive));}catch{restored=false;}
                if(coreChanged&&oldConfig!=null)try {if(await Task.Run(()=>HotRouting.Apply(oldConfig))!=null)restored=false;}catch{restored=false;}
                try{s.Save();}catch{restored=false;}
                string loginStatus161="Не применено: "+failure.Message+(restored?"":". Требуется проверить состояние маршрута.");
                laneTips.SetToolTip(genVpnSwitch,loginStatus161);NetMon.Note(loginStatus161);
            }
            } finally {
                loginBusy161=false;networkGate.Release();UpdateVpnUi();
                if(closeAfterLogin161&&!IsDisposed){closeAfterLogin161=false;BeginInvoke(new Action(Close));}
            }
        }
        async void GenVpnSwitched161() { await LoginPreference161(genVpnSwitch.Checked); }
    }
}
