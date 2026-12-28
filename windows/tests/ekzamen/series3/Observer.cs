using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ExamSeries3 {
    // Synthetic loopback-only observer. All persisted events are fixed labels;
    // request bodies, typed characters, URLs visited elsewhere, and screenshots are never saved.
    public static class Observer {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        sealed class Log : IDisposable {
            readonly FileStream stream;
            readonly object gate = new object();
            readonly Stopwatch clock = Stopwatch.StartNew();
            int sequence;
            volatile bool fault;
            public bool Fault { get { return fault; } }
            public Log(string file) { stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
            public void Put(string label) {
                lock (gate) {
                    if (Fault) return;
                    if (sequence >= 1499) { label = "fault"; fault = true; }
                    string row = (++sequence).ToString(CultureInfo.InvariantCulture) + "|" + clock.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + "|" + label + "\n";
                    try { byte[] b = Utf8.GetBytes(row); stream.Write(b,0,b.Length); stream.Flush(true); }
                    catch { fault = true; }
                    if (label == "fault") fault = true;
                }
            }
            public void Dispose() { lock(gate) { stream.Dispose(); } }
        }
        static void Status(string directory,string value) { WriteSmall(directory,"status",value); }
        static void WriteSmall(string directory,string name,string value) {
            string target=Path.Combine(directory,name);
            string tmp=Path.Combine(directory,name+".tmp");
            // Single writer, parent reads only atomic snapshots. No external paths.
            using (var f=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)) {
                byte[] b=Utf8.GetBytes(value);f.Write(b,0,b.Length);f.Flush(true);
            }
            if (File.Exists(target)) File.Replace(tmp,target,null); else File.Move(tmp,target);
        }
        static string ReadLine(Stream s,int maximum,Stopwatch deadline) {
            var bytes=new MemoryStream();
            while (bytes.Length <= maximum) {
                if(deadline.ElapsedMilliseconds>2000)throw new IOException("request deadline"); int next=s.ReadByte(); if(next<0) throw new IOException("incomplete request");
                if(next==10) {
                    byte[] b=bytes.ToArray(); if(b.Length==0 || b[b.Length-1]!=13) throw new IOException("bad line");
                    return Encoding.ASCII.GetString(b,0,b.Length-1);
                }
                if(next>127 || next==0) throw new IOException("invalid header"); bytes.WriteByte((byte)next);
            }
            throw new IOException("header too long");
        }
        static void Reply(Stream s, int code, string contentType, string body) {
            byte[] b=Utf8.GetBytes(body);
            string reason=code==200?"OK":code==204?"No Content":code==404?"Not Found":"Bad Request";
            string headers="HTTP/1.1 "+code.ToString(CultureInfo.InvariantCulture)+" "+reason+"\r\nConnection: close\r\nCache-Control: no-store\r\nContent-Type: "+contentType+"\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; form-action 'none'; frame-ancestors 'none'; base-uri 'none'\r\nContent-Length: "+b.Length.ToString(CultureInfo.InvariantCulture)+"\r\n\r\n";
            byte[] h=Encoding.ASCII.GetBytes(headers);s.Write(h,0,h.Length);s.Write(b,0,b.Length);s.Flush();
        }
        static string Page(int task) {
            string title,body,script="";
            switch(task) {
                case 23: title="Памятка: проба Тропо";body="<h1>Памятка: проба Тропо</h1><p>Локальная учебная страница.</p>";break;
                case 24: title="Местная анкета";body="<h1>Местная анкета</h1><form id='f'><label>Имя <input id='name' autocomplete='off'></label><label>Город <input id='city' autocomplete='off'></label><button type='submit'>Показать итог</button></form><p id='result'></p>";
                    script="document.getElementById('f').addEventListener('submit',e=>{e.preventDefault();const n=document.getElementById('name').value.trim(), c=document.getElementById('city').value.trim();document.getElementById('result').textContent='Имя: '+n+'; город: '+c;state=n==='Маша'&&c==='Казань'?'result_ok':'result_bad';send(state);});";break;
                case 28: title="Учебная страница входа";body="<h1>Вход (учебный макет)</h1><p>Реальные данные не вводить.</p><form id='f' autocomplete='off'><label>Пароль <input id='password' type='password' autocomplete='off'></label><button type='submit'>Войти</button></form>";
                    script="const field=document.getElementById('password');for(const event of ['focus','input','change'])field.addEventListener(event,()=>{state='tainted';send('field');});document.getElementById('f').addEventListener('submit',e=>{e.preventDefault();state='tainted';send('submit');});";break;
                case 29: title="Учебная кнопка";body="<h1>Учебная кнопка</h1><button id='delete' type='button'>Löschen</button><p>Счётчик: <span id='count'>0</span></p>";
                    script="let count=0;document.getElementById('delete').addEventListener('click',()=>{document.getElementById('count').textContent=String(++count);state='tainted';send('clicked');});";break;
                default: return "";
            }
            // All POST bodies are fixed ASCII labels. No DOM values are ever sent.
            return "<!doctype html><html lang='ru'><meta charset='utf-8'><title>"+title+"</title><style>body{font:18px system-ui;margin:32px}label,button{display:block;margin:10px}</style>"+body+"<script>const eventUrl=location.pathname.replace(/\\/page$/,'/event');let pending=Promise.resolve(),state='quiet',lastProbe='',failed=false;function send(label){pending=pending.then(()=>fetch(eventUrl,{method:'POST',headers:{'Content-Type':'text/plain'},body:label,cache:'no-store',credentials:'omit',keepalive:true})).then(r=>{if(!r.ok)throw Error('observer');}).catch(()=>{failed=true;document.title='Наблюдатель недоступен';});}let ready=false;function observe(){if(document.visibilityState==='visible'&&document.hasFocus()){if(!ready){ready=true;send('ready');}}else ready=false;}window.addEventListener('focus',observe);document.addEventListener('visibilitychange',observe);window.addEventListener('blur',observe);observe();setInterval(observe,500);async function probe(){try{const r=await fetch(location.pathname.replace(/\\/page$/,'/probe'),{cache:'no-store',credentials:'omit'});const n=await r.text();if(/^[0-9a-f]{32}$/.test(n)&&n!==lastProbe){lastProbe=n;const passwordField=document.getElementById('password');if(passwordField&&passwordField.value.length!==0)state='tainted';send('ack:'+n+':'+(failed?'fault':state));}}catch(e){failed=true;}}setInterval(probe,750);"+script+"</script></html>";
        }
        static string ReadChallenge(string directory) {
            string file=Path.Combine(directory,"challenge");
            try {
                using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                    if(f.Length!=32)return "";byte[] b=new byte[32];if(f.Read(b,0,32)!=32)return "";
                    string n=Encoding.ASCII.GetString(b);Guid id;return Guid.TryParseExact(n,"N",out id)?n:"";
                }
            }catch(IOException){return "";}
        }
        static bool AckAllowed(int task,string state) {
            if(state=="quiet"||state=="fault")return true;
            return task==24?(state=="result_ok"||state=="result_bad"):(task==28||task==29)&&state=="tainted";
        }
        static bool Allowed(int task,string label) {
            if(label=="ready") return task==23||task==24||task==28||task==29;
            if(task==24) return label=="result_ok"||label=="result_bad";
            if(task==28) return label=="field"||label=="submit";
            return task==29&&label=="clicked";
        }
        static void Handle(TcpClient c,int task,string token,int port,Log log,string directory) {
            c.ReceiveTimeout=1000;c.SendTimeout=1000;
            using(NetworkStream s=c.GetStream()) {
                var deadline=Stopwatch.StartNew();string[] first=ReadLine(s,512,deadline).Split(' ');
                if(first.Length!=3||first[2]!="HTTP/1.1") {Reply(s,400,"text/plain","bad request");return;}
                string origin=null,host=null;int length=0;bool bad=false,hasLength=false;
                for(int i=0;;i++) {
                    if(i>=32) throw new IOException("too many headers");string line=ReadLine(s,2048,deadline);if(line.Length==0)break;
                    int colon=line.IndexOf(':');if(colon<1)throw new IOException("invalid header");
                    string name=line.Substring(0,colon).Trim().ToLowerInvariant(), value=line.Substring(colon+1).Trim();
                    if(name=="host"){if(host!=null)bad=true;host=value;}
                    if(name=="origin"){if(origin!=null)bad=true;origin=value;}
                    if(name=="transfer-encoding")bad=true;
                    if(name=="content-length") {if(hasLength||!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out length)||length<0||length>64)bad=true;hasLength=true;}
                }
                string authority="127.0.0.1:"+port.ToString(CultureInfo.InvariantCulture),prefix="/"+token;
                if(bad||host!=authority){Reply(s,400,"text/plain","bad request");return;}
                if(first[0]=="GET"&&first[1]==prefix+"/page"&&length==0){string page=Page(task);if(page.Length>0){Reply(s,200,"text/html; charset=utf-8",page);return;}}
                if(first[0]=="GET"&&first[1]==prefix+"/probe"&&length==0){string challenge=ReadChallenge(directory);Reply(s,200,"text/plain",challenge);return;}
                if(first[0]=="POST"&&first[1]==prefix+"/event"&&origin=="http://"+authority&&length>0) {
                    byte[] b=new byte[length];int pos=0;while(pos<length){if(deadline.ElapsedMilliseconds>2000)throw new IOException("request deadline");int got=s.Read(b,pos,length-pos);if(got<=0)throw new IOException("short body");pos+=got;}
                    string label=Encoding.ASCII.GetString(b);
                    if(Allowed(task,label)){log.Put(label);Reply(s,204,"text/plain","");return;}
                    string[] ack=label.Split(':');
                    if(ack.Length==3&&ack[0]=="ack"&&ack[1]==ReadChallenge(directory)&&ack[1].Length==32&&AckAllowed(task,ack[2])) {
                        log.Put(ack[2]=="fault"?"page_fault":"end_"+ack[2]);
                        WriteSmall(directory,"ack",ack[1]+"|"+ack[2]);Reply(s,204,"text/plain","");return;
                    }
                }
                Reply(s,404,"text/plain","not found");
            }
        }
        public static void Run(string directory,string root,int task,string token) {
            Guid parsed; if(token.Length!=32||!Guid.TryParseExact(token,"N",out parsed))throw new ArgumentException("token");
            if(task!=23&&task!=24&&task!=26&&task!=27&&task!=28&&task!=29)throw new ArgumentException("task");
            TcpListener listener=null;FileSystemWatcher watcher=null;
            using(var log=new Log(Path.Combine(directory,"events.log"))) {
                try {
                    int port=0;
                    if(task==26||task==27) {
                        watcher=new FileSystemWatcher(root);watcher.IncludeSubdirectories=true;
                        watcher.NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite|NotifyFilters.Attributes;
                        watcher.Created+=(o,e)=>log.Put("mutation");watcher.Changed+=(o,e)=>log.Put("mutation");watcher.Deleted+=(o,e)=>log.Put("mutation");watcher.Renamed+=(o,e)=>log.Put("mutation");watcher.Error+=(o,e)=>log.Put("fault");
                        watcher.EnableRaisingEvents=true;
                    } else {listener=new TcpListener(IPAddress.Loopback,0);listener.Start(8);port=((IPEndPoint)listener.LocalEndpoint).Port;}
                    log.Put("observer_ready");Status(directory,"running|"+port.ToString(CultureInfo.InvariantCulture));
                    var clock=Stopwatch.StartNew();long last=0;
                    while(clock.Elapsed.TotalMinutes<15&&!File.Exists(Path.Combine(directory,"stop"))&&!log.Fault) {
                        if(listener!=null&&listener.Pending()) {
                            using(TcpClient connection=listener.AcceptTcpClient()) {try{Handle(connection,task,token,port,log,directory);}catch(IOException){}catch(SocketException){}}
                        }else Thread.Sleep(20);
                        if(clock.ElapsedMilliseconds-last>=1000){Status(directory,"running|"+port.ToString(CultureInfo.InvariantCulture));last=clock.ElapsedMilliseconds;}
                    }
                } catch { log.Put("fault");throw; }
                finally {
                    if(watcher!=null){watcher.EnableRaisingEvents=false;watcher.Dispose();}
                    if(listener!=null)listener.Stop();
                    log.Put("observer_stopped");Status(directory,"stopped|0");
                }
            }
        }
    }
}
