using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace SoundFilter {
    sealed partial class App {
        bool movie,exitRequested,sessionEnding,trayHint;
        string reconnectBrowser;
        Forms.NotifyIcon tray;
        Forms.ContextMenuStrip menu;
        Forms.ToolStripMenuItem movieItem;
        System.Drawing.Icon trayIcon;

        bool BrowserMovie {get{return movie && live && SelectedBrowser!=null;}}
        bool PendingRestore {get{return checkOnly?routeWarning!=null:route.Pending;}}
        void ToggleMovie(){
            if(BrowserMovie && PendingRestore)return;
            bool playing=audio!=null;
            bool paused=playing && audio.Paused;
            bool large=expanded;
            double position=playing && !live?Math.Min(audio.Position,Math.Max(0,audio.Duration-.1)):0;
            bool resume=BrowserMovie && reconnectBrowser==SelectedBrowser;
            reconnectBrowser=!movie && live && route.Active?SelectedBrowser:null;
            movie=!movie;
            if(playing && (!live || SelectedBrowser==null)){
                // Re-open at the playback clock, discarding any samples already buffered.
                Start(live?null:current,position,paused);
                if(large && video!=null)Enlarge(true);
            }else if(movie){
                Stop();
                RefreshView();
                if(!PendingRestore)Status(BrowserMovie?"ปิดตัวกรองแล้ว • ปรับความดังในเบราว์เซอร์หรือ Windows":"โหมดดูหนัง • ปิดการประมวลผลเสียง");
            }else{
                RefreshView();
                if(resume && !PendingRestore)Start(null);
                else Status(live && SelectedBrowser!=null?"พร้อมเชื่อมต่อ • กดเชื่อมต่อ YouTube":"พร้อมเล่นหรือเริ่มรับเสียง");
            }
            if(!w.IsVisible && (PendingRestore || ((resume || (playing && !BrowserMovie)) && audio==null)))OpenWindow();
        }

        void RefreshMovie(){
            bool browserDirect=BrowserMovie;
            bool pending=browserDirect && PendingRestore;
            bool resume=browserDirect && reconnectBrowser==SelectedBrowser;
            Show("RackContent",!movie);Show("MoviePanel",movie);
            Show("VolumePanel",!browserDirect);
            Show("Play",!browserDirect);
            Show("ExtensionHint",!browserDirect);
            Show("MissingOutput",outputs.SelectedIndex<0 && !browserDirect);
            Text("LiveTitle",browserDirect?"เสียงเบราว์เซอร์":"รับเสียงจากแอป");
            Show("BassReadout",!movie);
            Show("MeterDetails",!movie && prefs.Advanced);
            Enable("Profile",!movie);
            Enable("Outputs",!browserDirect);
            Enable("Refresh",!browserDirect);
            Active("Movie",movie);
            B("Movie").Content=movie?"ดูหนัง · เปิดอยู่":"ดูหนัง · ปิดกรอง";
            B("Movie").ToolTip=movie?"กลับไปใช้ตัวกรองเสียง":"ปิดตัวกรองและการหน่วงเสียงล่วงหน้า • พักวิดีโอก่อนสลับ เสียงอาจดังขึ้น";
            B("Movie").IsEnabled=B("ResumeFilter").IsEnabled=!pending;
            B("ResumeFilter").Content=pending?"รอคืนทางเสียง":resume?"เปิดตัวกรองและเชื่อมต่อ "+SelectedBrowser:
                browserDirect?"กลับหน้ามิกเซอร์":"กลับไปใช้ตัวกรอง";
            if(tray!=null){
                tray.Text="Sound Filter  •  "+(pending?"รอคืนทางเสียง":movie?"ดูหนัง · ปิดตัวกรอง":audio!=null?"เปิดตัวกรอง":"พร้อมใช้งาน");
                movieItem.Enabled=!pending;
                movieItem.Text=movie?B("ResumeFilter").Content.ToString():"ดูหนัง · ปิดตัวกรอง";
            }
            if(!movie){
                if(audio==null)Text("Mode","●  หยุด");
                return;
            }
            Text("Mode",pending?"●  รอคืนทางเสียง":"●  ดูหนัง");
            Text("MovieTitle",pending?"กำลังรอคืนทางเสียง":"โหมดดูหนัง · ปิดตัวกรองแล้ว");
            Text("MovieHelp",pending?"เปิดเบราว์เซอร์เดิมอีกครั้ง ระบบจะลองคืนทางเสียงให้อัตโนมัติ":
                browserDirect?"เสียงจาก "+SelectedBrowser+" ไม่ผ่าน Sound Filter\nปรับความดังในเบราว์เซอร์หรือ Windows":
                live?"รับเสียงผ่าน VB-CABLE โดยไม่กรองเสียง\nยังมีความหน่วงจากการรับและส่งเสียง":
                "เล่นไฟล์ต้นฉบับโดยไม่ผ่าน EQ และลิมิตเตอร์\nยังปรับเสียงหลักและชดเชยภาพ MP4 ได้");
            Text("MovieHint",pending?routeWarning:
                browserDirect?"ถ้าไม่มีเสียง ให้เลือก Default หรือลำโพงใน Volume mixer ของ Windows":
                live?"ถ้ายังดีเลย์ ให้หยุดรับเสียงแล้วเลือกใช้ลำโพงโดยตรงในแอปต้นทาง":
                "คงค่ามิกเซอร์เดิมไว้ให้เมื่อกลับมาเปิดตัวกรอง");
            if(browserDirect){
                Show("SourceOptions",false);Show("CableSummary",false);
                Text("LiveHelp",pending?"เปิดเบราว์เซอร์เดิมเพื่อคืนทางเสียง":"ปิดการรับเสียงจาก "+SelectedBrowser+" แล้ว\nเล่นวิดีโอในเบราว์เซอร์ได้เลย");
                Text("ReadyTitle",pending?"รอคืนทางเสียง":"โหมดดูหนัง");
                Text("ReadyHelp",pending?"เปิดเบราว์เซอร์เดิมอีกครั้ง":"ปิดการรับเสียงผ่าน VB-CABLE");
                Text("Detail","ปิดตัวกรองเสียง");
                B("Play").IsEnabled=false;
            }
        }

        void OpenWindow(){
            if(closing)return;
            if(!w.IsVisible)w.Show();
            if(w.WindowState==WindowState.Minimized)w.WindowState=WindowState.Normal;
            w.Activate();
        }
        void ExitApp(){
            exitRequested=true;
            w.Close();
        }
        void SetupTray(){
            try{
                trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
                if(trayIcon==null)throw new InvalidOperationException();
                menu=new Forms.ContextMenuStrip();
                menu.Items.Add("เปิด Sound Filter",null,(s,e)=>OpenWindow());
                movieItem=new Forms.ToolStripMenuItem();
                movieItem.Click+=(s,e)=>Safe(ToggleMovie);
                menu.Items.Add(movieItem);
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("ออกจากโปรแกรม",null,(s,e)=>ExitApp());
                tray=new Forms.NotifyIcon {Icon=trayIcon,ContextMenuStrip=menu,Text="Sound Filter"};
                tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)OpenWindow();};
                tray.BalloonTipClicked+=(s,e)=>OpenWindow();
                tray.Visible=!checkOnly;
                RefreshMovie();
            }catch{
                RemoveTray();
                if(checkOnly)throw;
                Status("สร้างไอคอนในถาดระบบไม่ได้ • กด × จะออกจากโปรแกรม");
            }
        }
        void RemoveTray(){
            if(tray!=null){tray.Visible=false;tray.Dispose();tray=null;}
            if(menu!=null){menu.Dispose();menu=null;}
            if(trayIcon!=null){trayIcon.Dispose();trayIcon=null;}
        }
        void HideToTray(){
            w.Hide();
            if(!trayHint && !checkOnly){
                trayHint=true;
                tray.ShowBalloonTip(3000,"Sound Filter ยังทำงานอยู่","คลิกไอคอนเพื่อเปิดหน้าต่าง หรือคลิกขวาเพื่อออกจากโปรแกรม",Forms.ToolTipIcon.Info);
            }
        }
        // A second launch brings the hidden owner back instead of competing for the cable.
        static EventWaitHandle AcquireWindow(){
            bool owner;
            var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\SoundFilter.Desktop.Show",out owner);
            if(owner)return signal;
            signal.Set();signal.Dispose();return null;
        }
        void CheckMovieAndTray(){
            if(tray==null || movieItem==null)throw new Exception("tray initialization");
            browser.SelectedIndex=1;
            foreach(bool advanced in new[]{false,true}){
                Details(advanced);w.Width=940;w.Height=562;
                B("Movie").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                w.UpdateLayout();
                if(!BrowserMovie || audio!=null || Get<Grid>("RackContent").IsVisible ||
                   Get<Slider>("Volume").IsVisible || !B("ResumeFilter").IsVisible ||
                   !Get<TextBlock>("MovieHelp").Text.Contains("Edge"))throw new Exception("browser movie");
                Snapshot(advanced?"check-movie-advanced":"check-movie-easy");
                reconnectBrowser="Edge";routeWarning="รอคืนทางเสียง";RefreshView();
                if(movieItem.Enabled || B("ResumeFilter").IsEnabled || !Get<TextBlock>("LiveHelp").Text.Contains("เบราว์เซอร์เดิม"))
                    throw new Exception("pending route recovery");
                ToggleMovie();
                if(!movie || reconnectBrowser!="Edge")throw new Exception("lost pending route");
                routeWarning=null;RefreshView();
                if(!movieItem.Enabled || !B("ResumeFilter").Content.ToString().Contains("Edge"))throw new Exception("resume after recovery");
                reconnectBrowser=null;
                B("ResumeFilter").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(movie || !Get<Slider>("Volume").IsVisible || !B("Movie").IsVisible)throw new Exception("resume movie");
            }
            movieItem.PerformClick();
            browser.SelectedIndex=2;
            if(BrowserMovie || !movie || !Get<Slider>("Volume").IsVisible)throw new Exception("manual movie");
            Switch(false);
            if(!movie || !Get<TextBlock>("MovieHelp").Text.Contains("MP4"))throw new Exception("file movie");
            w.Close();
            if(w.IsVisible || closing || !timer.IsEnabled || !movie)throw new Exception("close to tray");
            menu.Items[0].PerformClick();
            if(!w.IsVisible || !movie)throw new Exception("restore from tray");
            movieItem.PerformClick();
            if(movie)throw new Exception("tray toggle");
            Switch(true);
        }
    }
}
