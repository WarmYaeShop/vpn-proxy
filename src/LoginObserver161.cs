using System;
using System.Diagnostics;
using System.IO;
using System.Text;
namespace EpicUA {
    // Only final, documented-by-local-log markers are used; never the misleading "login success" line.
    public sealed class LoginSignals161 {
        public bool Capture {get;private set;}
        public string Phase {get;private set;}
        public LoginSignals161(bool armed){Capture=armed;Phase=armed?"Готов к входу":"Ожидание события входа";}
        public void Feed(string line) {
            if(line.Contains("OnHoYoPassLoginResult: login result with code: OK") &&
                System.Text.RegularExpressions.Regex.IsMatch(line,@"login result with code: OK(?:\W|$)")) {Capture=false;Phase="Вход завершён";}
            else if(line.Contains("ShowManualLoginWindow: show")||line.Contains("account password login start")||line.Contains("OnHoYoPassLogout")) {Capture=true;Phase="Вход и капча";}
            else if(line.Contains("OnHoYoPassLoginResult: login result with code: NetworkError")) {Phase="Ожидается повторный вход";}
        }
    }
    public sealed class LoginObserver161 {
        readonly string file;
        public LoginObserver161(string path=null) {file=path??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)+"Low",@"miHoYo\Genshin Impact\output_log.txt");}
        int pid=-1;long started,position;string head="",partial="";
        public LoginSignals161 Signals=new LoginSignals161(false);
        public void Poll() {
            var games=Process.GetProcessesByName("GenshinImpact");
            try {
                Observe(games.Length==1?games[0].Id:0,games.Length==1?games[0].StartTime.ToUniversalTime().Ticks:0,games.Length);
            } finally {foreach(var p in games)p.Dispose();}
        }
        public void Observe(int gamePid,long start,int count) {
                if(count==0) {pid=0;Signals=new LoginSignals161(true);SnapshotIdle();return;}
                if(count!=1){Signals=new LoginSignals161(false);return;}
                bool changed=pid!=gamePid||started!=start;
                if(changed) {
                    bool attaching=pid==-1;pid=gamePid;started=start;Signals=new LoginSignals161(!attaching);partial="";
                    // A restarted host must not replay yesterday's authentication markers or
                    // enable capture in an already running game's payment session.
                    // Begin at EOF; only fresh login events, or the next process, may rearm.
                    if(attaching){SnapshotIdle();return;}
                }
                if(!File.Exists(file)||File.GetLastWriteTimeUtc(file).Ticks<start-TimeSpan.FromSeconds(2).Ticks)return;
                using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    string identity=Head(f);if(identity!=head||f.Length<position){position=0;partial="";head=identity;}
                    if(f.Length-position>2097152){position=f.Length-2097152;partial="";}
                    f.Position=position;byte[] b=new byte[(int)Math.Min(2097152,f.Length-position)];int n=f.Read(b,0,b.Length);position+=n;
                    string[] lines=(partial+Encoding.UTF8.GetString(b,0,n)).Split('\n');partial=lines[lines.Length-1];if(partial.Length>32768)partial="";
                    for(int i=0;i<lines.Length-1;i++)Signals.Feed(lines[i]);
                }
        }
        static string Head(FileStream f){byte[] b=new byte[(int)Math.Min(256,f.Length)];int n=f.Read(b,0,b.Length);return Convert.ToBase64String(b,0,n);}
        void SnapshotIdle(){try{using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){head=Head(f);position=f.Length;partial="";}}catch{position=0;head="";}}
    }
}
