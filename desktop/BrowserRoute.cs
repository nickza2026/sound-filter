using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Serialization;
using NAudio.CoreAudioApi;

namespace SoundFilter {
    public sealed class RouteSnapshot {
        public string Browser, Image, Target, Console, Multimedia;
        public int ProcessId;
        public string Original(int role){return role==0?Console:Multimedia;}
    }

    // Keep one owner per user. Save both original roles before changing either.
    // A null endpoint is the user's "Default", not an error or a device name.
    public sealed class BrowserRoute {
        readonly string journal;
        FileStream owner;
        RouteSnapshot saved;
        readonly string folder;
        public bool Active { get {return saved!=null;} }
        public bool Pending { get {return !Active && File.Exists(journal);} }
        public BrowserRoute(string folder){
            this.folder=folder;
            journal=Path.Combine(folder,"pending-route.xml");
        }
        static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static string ProcessName(string browser){
            if(browser=="Chrome")return "chrome";
            if(browser=="Edge")return "msedge";
            throw new InvalidDataException("ต้องเลือก Chrome หรือ Edge");
        }
        // Prefer the process that owns the audio session. Chromium may run its
        // audio service separately, and not every child accepts policy calls.
        static HashSet<int> ActiveSessions(){
            var active=new HashSet<int>();
            try {
                using(var api=new MMDeviceEnumerator()){
                    foreach(var endpoint in api.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
                    using(endpoint) {
                        var sessions=endpoint.AudioSessionManager.Sessions;
                        for(int i=0;i<sessions.Count;i++)
                        using(var item=sessions[i]){
                            if((int)item.State==1)active.Add((int)item.GetProcessID);
                        }
                    }
                }
            }catch(COMException){}
            return active;
        }
        static IEnumerable<int> Pids(string browser,HashSet<int> active){
            var result=new List<int>();
            int session;
            using(var current=Process.GetCurrentProcess())session=current.SessionId;
            foreach(var p in Process.GetProcessesByName(ProcessName(browser)))
            using(p){
                try { if(p.SessionId==session && !p.HasExited)result.Add(p.Id); }
                catch(InvalidOperationException){}
                catch(System.ComponentModel.Win32Exception){}
            }
            return result.OrderByDescending(id=>active.Contains(id));
        }
        public static string SuggestedBrowser(){
            var active=ActiveSessions();
            bool chrome=Pids("Chrome",active).Any(active.Contains);
            bool edge=Pids("Edge",active).Any(active.Contains);
            return edge==chrome?null:edge?"Edge":"Chrome";
        }
        static string PathOf(int pid){
            using(var process=Process.GetProcessById(pid))return process.MainModule.FileName;
        }
        internal static int Find(IAppAudioPolicy policy,string browser,RouteSnapshot original=null){
            var candidates=Pids(browser,ActiveSessions());
            if(original!=null)candidates=candidates.OrderByDescending(id=>id==original.ProcessId);
            foreach(int pid in candidates){
                try {
                    if(original!=null && !Same(original.Image,PathOf(pid)))continue;
                    policy.Read(pid,0);policy.Read(pid,1);
                    return pid;
                }catch(ArgumentException){}catch(COMException){}catch(UnauthorizedAccessException){}
                catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}
            }
            throw new InvalidOperationException("เปิด YouTube และเล่นเพลงใน "+browser+" แล้วลองอีกครั้ง");
        }
        void Lock(){
            Directory.CreateDirectory(folder);
            try {owner=File.Open(Path.Combine(folder,"route.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){throw new IOException("Sound Filter อีกหน้าต่างกำลังจัดการเสียงเบราว์เซอร์");}
        }
        void Unlock(){if(owner!=null){owner.Dispose();owner=null;}}
        static void SetChecked(IAppAudioPolicy policy,int pid,int role,string value){
            policy.Write(pid,role,value);
            if(!Same(policy.Read(pid,role),value))
                throw new IOException("Windows ไม่ยืนยันการเปลี่ยนทางเสียง");
        }
        public void Connect(string browser,string endpoint){
            if(Pending)Restore();
            using(var policy=new AppAudioPolicy()){
                int pid=Find(policy,browser);
                Begin(policy,pid,browser,AppAudioPolicy.RenderPath(endpoint),PathOf(pid));
            }
        }
        internal void Begin(IAppAudioPolicy policy,int pid,string browser,string target,string image=null){
            if(Active)throw new InvalidOperationException("กำลังเชื่อมต่อ");
            Lock();
            try {
                if(File.Exists(journal))throw new IOException("มีค่าทางเสียงเดิมรอคืน");
                var snapshot=new RouteSnapshot {Browser=browser,Image=image,ProcessId=pid,Target=target,Console=policy.Read(pid,0),Multimedia=policy.Read(pid,1)};
                string temp=journal+".tmp";
                using(var stream=File.Create(temp)){
                    new XmlSerializer(typeof(RouteSnapshot)).Serialize(stream,snapshot);
                    stream.Flush(true);
                }
                File.Move(temp,journal);
                saved=snapshot;
                for(int role=0;role<=1;role++){
                    if(!Same(snapshot.Original(role),target))SetChecked(policy,pid,role,target);
                }
            }catch{
                try{if(Active)Undo(policy,pid);}
                finally{saved=null;Unlock();}
                throw;
            }
        }
        void Load(){
            if(saved!=null)return;
            using(var stream=File.OpenRead(journal))
                saved=(RouteSnapshot)new XmlSerializer(typeof(RouteSnapshot)).Deserialize(stream);
            ProcessName(saved.Browser);
            if(String.IsNullOrEmpty(saved.Target))throw new InvalidDataException("ไม่มีข้อมูลทางเสียงเดิม");
        }
        void Undo(IAppAudioPolicy policy,int pid){
            Exception failure=null;
            for(int role=0;role<=1;role++){
                try{
                    // Preserve changes made in Windows Volume Mixer while Live was running.
                    string original=saved.Original(role);
                    if(!Same(original,saved.Target) && Same(policy.Read(pid,role),saved.Target))
                        SetChecked(policy,pid,role,original);
                }catch(Exception e){failure=e;}
            }
            if(failure!=null)throw failure;
            File.Delete(journal);
        }
        public void Restore(){
            RestoreUsing(snapshot=>{
                using(var policy=new AppAudioPolicy())Undo(policy,Find(policy,snapshot.Browser,snapshot));
            });
        }
        internal void Restore(IAppAudioPolicy policy,Func<IAppAudioPolicy,string,int> find){
            RestoreUsing(snapshot=>Undo(policy,find(policy,snapshot.Browser)));
        }
        internal void RestoreUsing(Action<RouteSnapshot> restore){
            if(!Active && !Pending)return;
            if(owner==null)Lock();
            try {
                Load();
                restore(saved);
            }finally{saved=null;Unlock();}
        }
    }
}
