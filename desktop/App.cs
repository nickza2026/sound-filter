using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Serialization;
using NAudio.Wave;
using Forms = System.Windows.Forms;

[assembly: AssemblyVersion(SoundFilter.BuildInfo.Number+".0")]
[assembly: AssemblyFileVersion(SoundFilter.BuildInfo.Number+".0")]
[assembly: AssemblyInformationalVersion(SoundFilter.BuildInfo.Number)]
[assembly: AssemblyTitle("Sound Filter")]
[assembly: AssemblyProduct("Sound Filter Desktop")]
namespace SoundFilter {
    static class BuildInfo {
        public const string Number="0.6.0";
    }
    public class Preferences {
        public Tone Outdoor=new Tone(), Desk=Tone.Desk();
        public bool Small, Advanced, Video=true;
        public string Output,OutputId,InputId,Browser;
        public int VideoOffset;
        [XmlIgnore] public Tone Current {
            get {return Small?Desk:Outdoor;}
            set {if(Small)Desk=value;else Outdoor=value;}
        }
        internal static readonly string Dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SoundFilter");
        static readonly string FileName=Path.Combine(Dir,"settings.xml");
        public static Preferences Load(){
            try {
                using(var file=File.OpenRead(FileName)){
                    var p=(Preferences)new XmlSerializer(typeof(Preferences)).Deserialize(file);
                    p.Desk.Validate(); p.Outdoor.Validate();
                    p.VideoOffset=Math.Max(-500,Math.Min(500,p.VideoOffset));
                    return p;
                }
            } catch {return new Preferences();}
        }
        public void Save(){
            Directory.CreateDirectory(Dir);
            string temp=FileName+"."+Guid.NewGuid()+".tmp";
            using(var file=File.Create(temp)) new XmlSerializer(typeof(Preferences)).Serialize(file,this);
            if(File.Exists(FileName)) File.Replace(temp,FileName,null);
            else File.Move(temp,FileName);
        }
    }
    public sealed class Song {
        public string PathName {get;set;}
        public string Title {get{return Path.GetFileNameWithoutExtension(PathName);}}
        public string Kind {get{return Path.GetExtension(PathName).TrimStart('.').ToUpperInvariant()+"   /   "+Path.GetPathRoot(PathName);}}
        public bool Video {get{return Path.GetExtension(PathName).Equals(".mp4",StringComparison.OrdinalIgnoreCase);}}
    }

    sealed class App {
        readonly Window w;
        readonly Preferences prefs;
        readonly Controls controls=new Controls();
        readonly ObservableCollection<Song> queue=new ObservableCollection<Song>();
        readonly Dictionary<string,Slider> sliders=new Dictionary<string,Slider>();
        readonly BrowserRoute route;
        readonly ComboBox browser;
        readonly bool checkOnly;
        DateTime nextRecovery,signalDeadline;
        bool waitingForSignal;
        string routeWarning;
        string SelectedBrowser {get {return browser.SelectedIndex==0?"Chrome":browser.SelectedIndex==1?"Edge":null;}}
        string LiveButton {get{return SelectedBrowser==null?"เริ่มรับเสียง":"เชื่อมต่อ YouTube";}}
        readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
        readonly ListBox list;
        readonly ComboBox outputs,inputs,profiles;
        readonly Slider seek;
        readonly string[] bassNames={"Auto","Soft","Punch"};
        readonly string[] formats={".mp3",".wav",".flac",".mp4",".m4a",".aac",".wma"};
        Playback audio;
        Song current;
        Video video;
        bool live,loading,dragging,expanded;
        int ticks;
        enum Page { Bass, Levels, Video }
        Page page;
        readonly Action<double> inMeter,outMeter;
        static readonly Brush Green=ColorOf("#70EDC1"),Off=ColorOf("#233140"),Ink=ColorOf("#10251F");
        static Brush ColorOf(string s){var brush=(Brush)new BrushConverter().ConvertFromString(s);brush.Freeze();return brush;}
        T Get<T>(string id) where T:class {return (T)w.FindName(id);}
        Button B(string id){return Get<Button>(id);}
        void Click(string id,Action action){B(id).Click+=(s,e)=>Safe(action);}
        void Text(string id,string text){Get<TextBlock>(id).Text=text;}
        void Status(string text){
            string message=routeWarning==null?text:routeWarning+" • "+text;
            Text("Status",message);Get<TextBlock>("Status").ToolTip=message;
        }
        void RestoreRoute(){
            if(checkOnly)return;
            nextRecovery=DateTime.UtcNow.AddSeconds(5);
            try {
                route.Restore();
                routeWarning=null;
                Status("คืนทางเสียงเบราว์เซอร์แล้ว");
            } catch(Exception ex){
                routeWarning="รอคืนทางเสียง • "+ex.Message;
                Status("เปิดเบราว์เซอร์เดิมเพื่อให้โปรแกรมลองคืนค่าอีกครั้ง");
            }
        }
        void UpdateLive(){
            if(!live)return;
            string name=SelectedBrowser;
            Text("Track",name==null?"Live Input":"YouTube  ·  "+name);
            Text("Detail",(name==null?"Live":name)+"   →   VB-CABLE   →   Sound Filter");
            Text("LiveHelp",name==null?"ส่งเสียงไปที่ CABLE Input ด้วยตนเอง แล้วกดเริ่มรับเสียง โหมดนี้ไม่เปลี่ยนค่า Windows":
                "เปิดเพลงใน "+name+" แล้วกดเชื่อมต่อ YouTube ทุกแท็บจะผ่านตัวกรองจนกว่าจะหยุดหรือปิดโปรแกรม");
            if(audio==null)B("Play").Content=LiveButton;
        }
        void Active(string id,bool active){
            B(id).Background=active?Green:Off;B(id).Foreground=active?Ink:Brushes.WhiteSmoke;
        }
        static Visibility Vis(bool show){return show?Visibility.Visible:Visibility.Collapsed;}
        void Show(string id,bool show){Get<UIElement>(id).Visibility=Vis(show);}
        void Safe(Action action){
            try {action();} catch(Exception ex){Stop();Status("เกิดข้อผิดพลาด • "+ex.Message);}
        }
        static string Clock(double seconds){
            int n=(int)Math.Max(0,seconds);
            return (n/60)+":"+(n%60).ToString("00");
        }
        void AddSlider(string parent,string key,string label,double lo,double hi,double step,string unit,Action<double> assign){
            var panel=Get<StackPanel>(parent);
            var row=new DockPanel {Margin=new Thickness(0,6,0,0)};
            var value=new TextBlock {Foreground=Green,FontSize=13};
            DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);
            row.Children.Add(new TextBlock {Text=label});panel.Children.Add(row);
            var slider=new Slider {Minimum=lo,Maximum=hi,TickFrequency=step,SmallChange=step,LargeChange=step*3,IsSnapToTickEnabled=true};
            slider.Height=21;
            System.Windows.Automation.AutomationProperties.SetName(slider,label);
            sliders.Add(key,slider);
            Action update=()=>value.Text=slider.Value.ToString(unit==" dB"?"+0.#;-0.#;0":"0.#")+unit;
            slider.ValueChanged+=(s,e)=>{update();if(!loading){assign(slider.Value);Publish();}};
            update();panel.Children.Add(slider);
        }
        Action<double> Meter(string label){
            var row=new DockPanel {Margin=new Thickness(0,7,0,0)};
            var number=new TextBlock {Text="—",Width=49,TextAlignment=TextAlignment.Right,FontSize=12};
            DockPanel.SetDock(number,Dock.Right);row.Children.Add(number);
            row.Children.Add(new TextBlock {Text=label,Width=33,FontSize=13});
            var rail=new Grid {Height=7,Background=Off};
            var bar=new Border {Background=Green,HorizontalAlignment=HorizontalAlignment.Left};
            rail.Children.Add(bar);row.Children.Add(rail);Get<StackPanel>("Meters").Children.Add(row);
            return v=>{
                double db=20*Math.Log10(Math.Max(v,.000001));
                number.Text=db<-60?"—":db.ToString("0.0");
                bar.Width=rail.ActualWidth*Dsp.Clamp((db+60)/60,0,1);
                bar.Background=db>-3?Brushes.SandyBrown:Green;
            };
        }
        void Enable(string id,bool on){
            var panel=Get<UIElement>(id);
            panel.IsEnabled=on;panel.Opacity=on?1:.48;
        }
        void ShowPage(Page requested){
            bool advanced=prefs.Advanced;
            bool movie=advanced && !live && audio!=null && current!=null && current.Video;
            page=(!advanced || (requested==Page.Video && !movie))?Page.Bass:requested;
            Show("RackTabs",advanced);Show("VideoTab",movie);
            Active("BassTab",page==Page.Bass);Active("LevelsTab",page==Page.Levels);Active("VideoTab",page==Page.Video);
            Show("BassPage",page==Page.Bass);Show("LowCutSettings",advanced);
            Show("LevelsPage",!advanced || page==Page.Levels);
            Show("EqSettings",advanced);Show("TrimSettings",advanced);
            Show("VideoPage",page==Page.Video);
            Enable("SyncSettings",prefs.Video);
        }
        void Frequency(Tone tone,double actual,double gain=0){
            string amount=tone.BassMode==0 && actual<=0?"—":
                (actual>0?gain:tone.Bass).ToString("+0.#;-0.#;0")+" dB";
            Text("BassGain",controls.Compare?"เทียบเสียง":amount);
            string hz=tone.BassMode==0 && actual<=0?
                tone.BassCenter(0).ToString("0")+"–"+tone.BassCenter(1).ToString("0"):
                (actual>0?actual:tone.BassCenter(0)).ToString("0");
            Text("BassFrequency",controls.Compare?"ข้าม EQ":hz+" Hz");
            string voice=tone.BassMode==1?"นุ่มลึก":tone.BassMode==2?"กระแทก":"อัตโนมัติ";
            Text("BassVoice",controls.Compare?"ข้าม EQ":voice+"  ·  "+hz+" Hz");
        }
        void Publish(){
            var tone=prefs.Current.Copy();
            tone.Small=prefs.Small;
            controls.Tone=tone;
            bool apply=!controls.Compare;
            bool automatic=tone.BassMode==0;
            Show("BassSettings",!automatic);Show("AutoBassSettings",automatic);
            double amount=automatic?tone.AutoMax:tone.Bass;
            B("Flat").Content=automatic?"ปิด":"0 dB";
            Enable("BassControls",apply);Enable("AutoControls",apply);
            Enable("CutSettings",tone.CutEnabled);
            Active("Flat",amount==0);Active("Full",amount==6);Active("Heavy",amount==9);
            Frequency(tone,0);
            Text("BassHint",!apply?"กำลังเทียบเสียง • เบสถูกปิด":
                automatic?(amount==0?"ปิดการปรับเบส • เลือกเพดานเพื่อเปิด":"เติมเมื่อเบสบาง ลดเมื่อเบสล้น"):
                tone.Bass==0 && tone.Balance==0?"เพิ่มเบสเพื่อฟังความต่างของแต่ละโหมด":
                tone.Bass==0?"เลือก +6 dB เพื่อฟังความต่างของเบส":
                tone.BassCenter(0)>tone.BassCenter(0,false)?"ปรับจุดเน้นเบสขึ้นตาม Low Cut":
                tone.Bass>=6?"ถ้าเสียงแตกหรืออั้น ให้ลดเบสลง":"ปรับได้ตั้งแต่ −6 ถึง +12 dB");
            Text("LevelHint",!apply?"กำลังเทียบเสียง • ข้าม EQ และการปรับดังอัตโนมัติ":
                "ช่วยให้แต่ละเพลงดังใกล้กัน • 0% คือปิด");
            for(int i=0;i<3;i++)Active(bassNames[i],i==tone.BassMode);
        }
        void Apply(){
            loading=true;var t=prefs.Current;
            profiles.SelectedIndex=prefs.Small?1:0;
            sliders["level"].Value=t.Level;sliders["bass"].Value=t.Bass;sliders["max"].Value=t.AutoMax;sliders["cut"].Value=t.Cut;
            sliders["warmth"].Value=t.Warmth;sliders["balance"].Value=t.Balance;sliders["trim"].Value=t.Trim;
            sliders["sync"].Value=prefs.VideoOffset;
            Get<CheckBox>("CutOn").IsChecked=t.CutEnabled;
            Get<CheckBox>("ShowVideo").IsChecked=prefs.Video;
            loading=false;
            Details(prefs.Advanced);Publish();
        }
        void Details(bool advanced){
            prefs.Advanced=advanced;
            Active("Easy",!advanced);Active("Advanced",advanced);ShowPage(page);
        }
        bool Approve(Tone target){
            double rise=target.Trim-prefs.Current.Trim;
            return audio==null || rise<=3 || MessageBox.Show(w,"ระดับส่งออกจะเพิ่ม "+rise+" dB ลดเสียงก่อนเปลี่ยน ยืนยันหรือไม่","Sound Filter",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        }
        void Devices(){
            Stop();
            var previous=outputs.SelectedItem as AudioDevice;
            var source=inputs.SelectedItem as AudioDevice;
            var speakers=AudioDevice.Scan(false);
            var cables=AudioDevice.Scan(true).Where(d=>Playback.IsCable(d.Name)).ToList();
            var selected=previous!=null?AudioDevice.Match(speakers,previous.Id,previous.Name)
                :prefs.Output!=null?AudioDevice.Match(speakers,prefs.OutputId,prefs.Output)
                :AudioDevice.DefaultOutput(speakers);
            var cable=source!=null?AudioDevice.Match(cables,source.Id,source.Name)
                :prefs.InputId!=null?AudioDevice.Match(cables,prefs.InputId,null)
                :cables.FirstOrDefault(d=>d.MainCapture)??cables.FirstOrDefault();
            outputs.ItemsSource=speakers;inputs.ItemsSource=cables;
            outputs.SelectedItem=selected;inputs.SelectedItem=cable;
            if(selected!=null){prefs.Output=selected.Name;prefs.OutputId=selected.Id;}
            if(cable!=null)prefs.InputId=cable.Id;
            Status(selected==null?"เลือกอุปกรณ์เสียงออกก่อนเริ่ม":"ตรวจช่องเสียงออกและลดมิกเซอร์ก่อนเริ่มเล่น");
        }
        void Switch(bool isLive){
            if(live==isLive)return;
            Stop();live=isLive;ShowPage(page);
            Active("Files",!live);Active("Live",live);
            Show("Library",!live);Show("LivePane",live);Show("TimeBar",!live);
            Show("Prev",!live);Show("Next",!live);Show("Repeat",!live);
            if(live)UpdateLive();
            else{
                Text("Track",current==null?"พร้อมเล่นเพลง":current.Title);
                Text("Detail","ไฟล์ในเครื่องและแฟลชไดรฟ์");
                B("Play").Content="▶  เล่น";
            }
            Status(live?(inputs.SelectedIndex<0?"ไม่พบ VB-CABLE • ติดตั้งไดรเวอร์หรือใช้ส่วนขยายเดิม":"ตรวจเส้นทางเสียงก่อนเริ่มรับสัญญาณ"):"เลือกไฟล์หรือดับเบิลคลิกในคิว");
        }
        void AddFiles(IEnumerable<string> paths){
            Switch(false);
            Get<TextBox>("Search").Clear();
            Song first=null;
            foreach(string path in paths){
                if(!formats.Contains(Path.GetExtension(path).ToLowerInvariant()))continue;
                var song=new Song {PathName=path};queue.Add(song);if(first==null)first=song;
            }
            if(first!=null && audio==null){list.SelectedItem=first;list.ScrollIntoView(first);}
            Status(first==null?"ไม่พบไฟล์ที่รองรับ":"เพิ่มไฟล์แล้ว • ดับเบิลคลิกเพลงในคิวเพื่อเล่น");
        }
        void Browse(){
            var dialog=new Microsoft.Win32.OpenFileDialog {Multiselect=true,Filter="Music & Video|*.mp3;*.wav;*.flac;*.mp4;*.m4a;*.aac;*.wma"};
            if(dialog.ShowDialog(w)==true)AddFiles(dialog.FileNames);
        }
        void Folder(){
            using(var pick=new Forms.FolderBrowserDialog {Description="เลือกโฟลเดอร์เพลงหรือแฟลชไดรฟ์",ShowNewFolderButton=false})
                if(pick.ShowDialog()==Forms.DialogResult.OK)AddFiles(Directory.EnumerateFiles(pick.SelectedPath).OrderBy(x=>x));
        }
        void Move(int delta){
            var song=list.SelectedItem as Song;int idx=queue.IndexOf(song);
            if(idx>=0 && idx+delta>=0 && idx+delta<queue.Count){queue.Move(idx,idx+delta);list.SelectedItem=song;}
        }
        void Clear(bool all){
            var song=list.SelectedItem as Song;
            if(all || current==song){
                Stop();current=null;Text("Track","พร้อมเล่นเพลง");Text("Detail","ลากไฟล์มาวางในคิว");
            }
            if(all)queue.Clear();else if(song!=null)queue.Remove(song);
        }
        void Enlarge(bool large){
            expanded=large;
            Get<ColumnDefinition>("Left").Width=new GridLength(large?0:258);
            Get<ColumnDefinition>("Right").Width=new GridLength(large?0:296);
            B("Expand").Content=large?"ย่อภาพ":"ขยายภาพ";
        }
        void HideVideo(){
            if(video!=null){video.Dispose();video=null;}
            timer.Interval=TimeSpan.FromMilliseconds(100);
            Get<Grid>("VideoHost").Children.Clear();
            Show("Detail",true);Show("VideoLevels",false);
            Show("VideoHost",false);Show("Expand",false);Show("Artwork",true);Enlarge(false);
        }
        void StartVideo(){
            HideVideo();
            if(!prefs.Video || audio==null || live || current==null || !current.Video)return;
            timer.Interval=TimeSpan.FromMilliseconds(20);
            video=new Video(current.PathName,audio.Position+prefs.VideoOffset*.001,frame=>{
                Get<Grid>("VideoHost").Children.Add(new Image {Source=frame,Stretch=Stretch.Uniform});
                Show("Detail",false);Show("VideoLevels",true);
                Show("VideoHost",true);Show("Artwork",false);Show("Expand",true);
            },message=>{HideVideo();Status("ถอดภาพไม่ได้ • เล่นเสียงต่อ • "+message);});
        }
        void Align(){
            if(video!=null && audio!=null)video.Sync(audio.Position+prefs.VideoOffset*.001);
        }
        void Stop(){
            var old=audio;audio=null;waitingForSignal=false;
            HideVideo();
            dragging=false;seek.Value=0;seek.IsEnabled=false;
            Text("Elapsed","0:00");Text("Duration","0:00");
            B("Play").Content=live?LiveButton:"▶  เล่น";
            Text("Mode","●  หยุด");inMeter(0);outMeter(0);Text("Limiter","Limiter   0.0 dB");
            Text("SignalTitle","รอสัญญาณ");Text("LevelReading","ปรับดัง   —");
            Frequency(controls.Tone,0);ShowPage(page);
            Status("หยุดเล่นแล้ว");
            try {if(old!=null)old.Dispose();}
            finally {if(route.Active)RestoreRoute();}
        }
        void Start(Song song,double offset=0,bool pause=false){
            if(!live && song==null){Status("เลือกไฟล์เพลงหรือวิดีโอก่อน");return;}
            Stop();
            if(outputs.SelectedIndex<0){Status("เลือกอุปกรณ์เสียงออก");return;}
            if(live && inputs.SelectedIndex<0){Status("ไม่พบ CABLE Output • ใช้ส่วนขยาย Chrome เดิมได้");return;}
            if(!live) {
                current=song;list.SelectedItem=song;
                if(list.Items.Contains(song))list.ScrollIntoView(song);
                Text("Track",song.Title);Get<TextBlock>("Track").ToolTip=song.PathName;
            }
            audio=new Playback(controls,(player,error)=>{
                if(audio!=player)return;
                Safe(()=>{
                    Stop();
                    if(error!=null)Status("หยุดเล่น • "+error.Message);
                    else if(!live)Skip(1,true);
                });
            },Status);
            try {
                var cable=live?inputs.SelectedItem as AudioDevice:null;
                string target=live && SelectedBrowser!=null?AudioDevice.BrowserDestination(cable,AudioDevice.Scan(false)):null;
                audio.Start(live?null:song.PathName,(AudioDevice)outputs.SelectedItem,cable,offset,pause);
                if(target!=null){
                    route.Connect(SelectedBrowser,target);
                    routeWarning=null;
                    waitingForSignal=true;
                    signalDeadline=DateTime.UtcNow.AddSeconds(5);
                }
            } catch(Exception ex) {
                Stop();Status((live?"รับเสียงไม่ได้ • ":"เล่นไม่ได้ • ")+ex.Message);return;
            }
            seek.Maximum=Math.Max(audio.Duration,1);seek.IsEnabled=!live && audio.Duration>0;
            Text("Duration",Clock(audio.Duration));
            Text("Detail",(live?"LIVE":song.Kind)+"    •    "+audio.Processor.WaveFormat.SampleRate+" Hz    •    Stereo");
            Playing(pause);ShowPage(page);
            Status(live?(route.Active?"ตั้งทางเสียง "+SelectedBrowser+" แล้ว • รอสัญญาณจาก VB-CABLE":"รับเสียงจาก VB-CABLE แบบกำหนดเอง"):"กำลังใช้ "+outputs.SelectedItem);
            StartVideo();
        }
        void Playing(bool paused){
            Text("Mode",paused?"●  พัก":live?"●  LIVE":"●  เล่นอยู่");
            B("Play").Content=live?"หยุดรับเสียง":paused?"▶  เล่น":"Ⅱ  พัก";
        }
        void Toggle(){
            if(audio==null){Start(live?null:list.SelectedItem as Song ?? list.Items.Cast<Song>().FirstOrDefault());return;}
            if(live){Stop();return;}
            if(audio.Paused){audio.Play();}
            else {audio.Pause();}
            Playing(audio.Paused);
        }
        void Skip(int delta,bool automatic){
            if(queue.Count==0 || live)return;
            int index=queue.IndexOf(current);
            int next=index<0?0:index+delta;
            if(automatic && next>=queue.Count && Get<CheckBox>("Repeat").IsChecked!=true){Status("เล่นครบคิวแล้ว");return;}
            Start(queue[(next+queue.Count)%queue.Count]);
        }
        void Tick(){
            if(!checkOnly && !route.Active && DateTime.UtcNow>=nextRecovery){
                nextRecovery=DateTime.UtcNow.AddSeconds(5);
                if(route.Pending)RestoreRoute();
            }
            if(audio==null)return;
            if(video!=null){Align();if(++ticks%5!=0)return;}
            var dsp=audio.Processor;
            inMeter(audio.Paused?0:dsp.PeakIn);outMeter(audio.Paused?0:dsp.PeakOut);
            Text("SignalTitle",audio.Paused?"พักเพลง":dsp.PeakIn<.0001f?"ไม่มีเสียงเข้า":controls.Compare?"เทียบเสียง • ข้าม EQ":"กำลังปรับเสียง");
            Text("LevelReading",controls.Compare || controls.Tone.Level==0?"ปรับดัง   ปิด":"ปรับดัง   "+dsp.Adjustment(0).ToString("+0.0;-0.0;0.0")+" dB");
            Text("Limiter","Limiter   "+(-dsp.Reduction).ToString("0.0")+" dB");
            Frequency(controls.Tone,dsp.BassHz,dsp.BassGain);
            if(video!=null)Text("VideoLevels",Get<TextBlock>("BassGain").Text+"   •   "+Get<TextBlock>("Limiter").Text);
            if(live){
                if(waitingForSignal && dsp.PeakIn>.0001f) {
                    waitingForSignal=false;
                    Status("รับสัญญาณจาก VB-CABLE แล้ว • "+SelectedBrowser+" → "+outputs.SelectedItem);
                } else if(waitingForSignal && DateTime.UtcNow>=signalDeadline){
                    Status("ยังไม่มีเสียงเข้า • ลองพักแล้วเล่น YouTube ใหม่ หรือตรวจเบราว์เซอร์ที่เลือก");
                    signalDeadline=DateTime.MaxValue;
                }
                return;
            }
            var now=audio.Position;
            if(!dragging)seek.Value=now;
            Text("Elapsed",Clock(seek.Value));
        }
        void Configure(){
            profiles.Items.Add("กลางแจ้ง  ·  Order 6 + PS-15");profiles.Items.Add("ลำโพงโต๊ะ  ·  Desktop");
            AddSlider("LevelSettings","level","ปรับความดังอัตโนมัติ",0,100,1,"%",v=>prefs.Current.Level=(int)v);
            AddSlider("AutoBassSettings","max","เพิ่มเบสสูงสุด",0,12,.5," dB",v=>prefs.Current.AutoMax=v);
            AddSlider("BassSettings","bass","เพิ่ม / ลดเบส",-6,12,.5," dB",v=>prefs.Current.Bass=v);
            AddSlider("CutSettings","cut","ลดเสียงต่ำกว่า",20,150,1," Hz",v=>prefs.Current.Cut=(int)v);
            AddSlider("EqSettings","warmth","ความอิ่ม · 175 Hz",-3,2,.5," dB",v=>prefs.Current.Warmth=v);
            AddSlider("EqSettings","balance","ปรับ EQ อัตโนมัติ",0,100,1,"%",v=>prefs.Current.Balance=(int)v);
            AddSlider("TrimSettings","trim","ระดับส่งออก",-18,0,.5," dB",v=>prefs.Current.Trim=v);
            AddSlider("SyncSettings","sync","ชดเชยภาพ",-500,500,10," ms",v=>{prefs.VideoOffset=(int)v;Align();});
            profiles.SelectionChanged+=(s,e)=>{
                if(loading)return;
                bool small=profiles.SelectedIndex==1;
                if(Approve(small?prefs.Desk:prefs.Outdoor))prefs.Small=small;
                Apply();
            };
            Get<CheckBox>("CutOn").Click+=(s,e)=>{prefs.Current.CutEnabled=Get<CheckBox>("CutOn").IsChecked==true;Publish();};
            Get<CheckBox>("ShowVideo").Click+=(s,e)=>Safe(()=>{prefs.Video=Get<CheckBox>("ShowVideo").IsChecked==true;ShowPage(page);StartVideo();});
            Click("BassTab",()=>ShowPage(Page.Bass));Click("LevelsTab",()=>ShowPage(Page.Levels));Click("VideoTab",()=>ShowPage(Page.Video));
            Action<double> setBass=db=>sliders[prefs.Current.BassMode==0?"max":"bass"].Value=db;
            Click("Flat",()=>setBass(0));Click("Full",()=>setBass(6));Click("Heavy",()=>setBass(9));
            Click("Easy",()=>Details(false));Click("Advanced",()=>Details(true));
            for(int i=0;i<3;i++){int mode=i;Click(bassNames[i],()=>{prefs.Current.BassMode=mode;Publish();});}
            Click("Compare",()=>{
                controls.Compare=!controls.Compare;Active("Compare",controls.Compare);
                B("Compare").Content=controls.Compare?"เปิด EQ คืน":"เทียบเสียง";
                Publish();
                Status(controls.Compare?"ข้าม EQ และปรับดังอัตโนมัติ • คง Low Cut ระดับส่งออกและลิมิตเตอร์":"เปิดการกรองตามโปรไฟล์");
            });
            Click("Reset",()=>{Tone t=prefs.Small?Tone.Desk():new Tone();if(Approve(t)){prefs.Current=t;Apply();}});
            Apply();
        }
        bool updating,closing;
        string restartPath;
        async void CheckUpdate(object sender,RoutedEventArgs args){
            if(checkOnly || updating)return;
            updating=true;
            var button=B("UpdateApp");
            button.IsEnabled=false;
            button.Content="กำลังตรวจ…";
            try{
                var update=await Task.Run(()=>Update.Check(new Version(BuildInfo.Number)));
                if(closing)return;
                if(update==null){
                    MessageBox.Show(w,"ใช้รุ่นล่าสุดอยู่แล้ว  •  v"+BuildInfo.Number,"Sound Filter");
                    return;
                }
                button.Content="กำลังโหลด…";
                var path=await Task.Run(()=>update.Download(Path.Combine(Preferences.Dir,"versions")));
                if(closing)return;
                string prompt="ดาวน์โหลดและตรวจสอบ v"+update.Version+" แล้ว เปิดรุ่นใหม่เลยไหม?\n\n"+
                    "โปรแกรมจะหยุดเล่น บันทึกค่า และคืนทางเสียงเดิม คิวเพลงจะไม่ถูกย้าย\n"+
                    "ถ้าใช้ YouTube ให้พักเพลงก่อน เพราะเสียงทางตรงอาจดังขึ้น\n\n"+
                    "เปิดครั้งหน้าจาก\n"+path+"\n\nรุ่นเดิมยังอยู่ที่เดิม";
                button.Content="พร้อมเปิด";
                if(MessageBox.Show(w,prompt,"อัปเดต Sound Filter",MessageBoxButton.YesNo,
                    MessageBoxImage.Information,MessageBoxResult.No)==MessageBoxResult.Yes){
                    restartPath=path;
                    w.Close();
                }
            }catch(Exception ex){
                if(closing)return;
                var error=ex as System.Net.WebException;
                var response=error==null?null:error.Response as System.Net.HttpWebResponse;
                string message=response!=null && (int)response.StatusCode==404?
                    "ยังไม่มีรุ่นที่เผยแพร่บน GitHub":"ตรวจหรือดาวน์โหลดอัปเดตไม่ได้\n"+ex.Message;
                if(response!=null)response.Dispose();
                MessageBox.Show(w,message+"\n\n"+Update.Releases,"Sound Filter",MessageBoxButton.OK,MessageBoxImage.Warning);
            }finally{
                updating=false;
                button.IsEnabled=true;
                button.Content="ตรวจอัปเดต";
            }
        }
        public App(Window window,bool testing){
            w=window;prefs=testing?new Preferences():Preferences.Load();
            // Fit the client area on notebooks with high Windows display scaling.
            var viewport=Get<Border>("Viewport");
            viewport.SizeChanged+=(s,e)=>{
                double scale=Math.Min(1,Math.Min(e.NewSize.Width/920,e.NewSize.Height/520));
                if(scale>0)Get<Grid>("Surface").LayoutTransform=scale<1?new ScaleTransform(scale,scale):Transform.Identity;
            };
            w.Title="Sound Filter  •  Desktop v"+BuildInfo.Number;
            Text("VersionLabel","DESKTOP   /   v"+BuildInfo.Number);
            checkOnly=testing;
            B("UpdateApp").Click+=CheckUpdate;
            route=new BrowserRoute(Preferences.Dir);
            browser=Get<ComboBox>("Browser");
            browser.Items.Add("Google Chrome");browser.Items.Add("Microsoft Edge");browser.Items.Add("ตั้งค่าเอง · Live");
            string preferred=prefs.Browser;
            if(!testing && preferred==null){
                try{preferred=BrowserRoute.SuggestedBrowser();}catch{preferred=null;}
            }
            bool supported=AppAudioPolicy.Available();
            browser.SelectedIndex=!supported || preferred=="Manual"?2:preferred=="Edge"?1:0;
            browser.IsEnabled=supported;
            profiles=Get<ComboBox>("Profile");outputs=Get<ComboBox>("Outputs");inputs=Get<ComboBox>("Inputs");
            seek=Get<Slider>("Seek");list=Get<ListBox>("Queue");list.ItemsSource=queue;
            inMeter=Meter("เข้า");outMeter=Meter("ออก");
            Configure();Active("Files",true);
            Devices();
            if(!testing && route.Pending)RestoreRoute();
            outputs.SelectionChanged+=(s,e)=>{
                if(audio!=null)Stop();
                var d=outputs.SelectedItem as AudioDevice;
                if(d!=null){prefs.Output=d.Name;prefs.OutputId=d.Id;}
            };
            inputs.SelectionChanged+=(s,e)=>{
                if(live && audio!=null)Stop();
                var d=inputs.SelectedItem as AudioDevice;
                if(d!=null)prefs.InputId=d.Id;
            };
            browser.SelectionChanged+=(s,e)=>{
                if(live && audio!=null)Stop();
                prefs.Browser=SelectedBrowser??"Manual";
                UpdateLive();
            };
            Click("Files",()=>Switch(false));Click("Live",()=>Switch(true));
            Click("Refresh",Devices);Click("Play",Toggle);Click("Stop",Stop);
            Click("Sonar",()=>{Stop();Status("หยุดรับเสียงแล้ว • ใช้เอาต์พุตเดิมใน SONAR");});
            Click("Next",()=>Skip(1,false));Click("Prev",()=>Skip(-1,false));
            Click("Add",Browse);Click("Folder",Folder);
            Click("Up",()=>Move(-1));Click("Down",()=>Move(1));
            Click("Remove",()=>Clear(false));Click("Clear",()=>Clear(true));
            Click("Expand",()=>Enlarge(!expanded));
            list.MouseDoubleClick+=(s,e)=>{if(list.SelectedItem!=null && ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject)!=null)Safe(()=>Start((Song)list.SelectedItem));};
            queue.CollectionChanged+=(s,e)=>Text("Total",queue.Count+" รายการ");
            Text("Total","0 รายการ");
            Get<TextBox>("Search").TextChanged+=(s,e)=>{
                string q=Get<TextBox>("Search").Text.Trim();
                Show("SearchHint",Get<TextBox>("Search").Text.Length==0);
                list.Items.Filter=entry=>((Song)entry).Title.IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0;
            };
            w.Drop+=(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))Safe(()=>AddFiles(((string[])e.Data.GetData(DataFormats.FileDrop)).SelectMany(x=>Directory.Exists(x)?Directory.EnumerateFiles(x):new[]{x})));};
            var volume=Get<Slider>("Volume");Text("VolumeText","60%");
            volume.ValueChanged+=(s,e)=>{controls.Volume=(int)volume.Value;Text("VolumeText",controls.Volume+"%");};
            seek.PreviewMouseLeftButtonDown+=(s,e)=>dragging=true;
            seek.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,new MouseButtonEventHandler((s,e)=>{
                if(dragging && audio!=null && !live){
                    bool big=expanded;double pos=seek.Value;bool pause=audio.Paused;
                    Safe(()=>{Start(current,Math.Min(pos,Math.Max(0,audio.Duration-.1)),pause);if(big && video!=null)Enlarge(true);});
                }
                dragging=false;
            }),true);
            w.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape && expanded){Enlarge(false);e.Handled=true;}
                if(e.Key==Key.Space && !(e.OriginalSource is TextBox) && !(e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase) && !(e.OriginalSource is ComboBox)){
                    e.Handled=true;if(!e.IsRepeat)Safe(Toggle);
                }
                if(e.Key==Key.Enter && list.IsKeyboardFocusWithin && list.SelectedItem!=null)Safe(()=>Start((Song)list.SelectedItem));
            };
            timer.Tick+=(s,e)=>Safe(Tick);timer.Start();
            w.Closing+=(s,e)=>{
                closing=true;timer.Stop();Stop();
                bool ready=!route.Pending;
                if(!testing && !ready)
                    MessageBox.Show(w,routeWarning+"\nเปิดเบราว์เซอร์เดิมและเปิด Sound Filter อีกครั้งเพื่อคืนค่า","Sound Filter");
                if(!testing)try{prefs.Save();}catch(Exception ex){ready=false;MessageBox.Show("บันทึกค่าไม่ได้ "+ex.Message);}
                if(restartPath!=null && !ready){
                    restartPath=null;closing=false;e.Cancel=true;timer.Start();
                    Status("ยังไม่เปลี่ยนรุ่น • โปรดตรวจการคืนทางเสียงและการบันทึกค่า");
                }
            };
        }
        void CheckRack(){
            Action<string> press=id=>B(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach(var size in new[]{new Size(890,470),new Size(940,562),new Size(1090,615),new Size(1366,768)}){
                w.Width=size.Width;w.Height=size.Height;
                foreach(string tab in new[]{"Easy","Advanced","LevelsTab","BassTab"}){
                    press(tab);w.UpdateLayout();
                    var rack=Get<StackPanel>("RackContent");
                    var bounds=rack.TransformToAncestor(Get<Border>("Rack")).TransformBounds(new Rect(rack.RenderSize));
                    var area=Get<Border>("Viewport");
                    var screen=rack.TransformToAncestor(area).TransformBounds(new Rect(rack.RenderSize));
                    if(screen.Bottom>area.ActualHeight || screen.Right>area.ActualWidth ||
                       bounds.Bottom>Get<Border>("Rack").ActualHeight || bounds.Width<215 ||
                       B("VideoTab").IsVisible || sliders["sync"].IsVisible ||
                       sliders["cut"].IsVisible!=(tab=="Advanced" || tab=="BassTab") ||
                       sliders["trim"].IsVisible!=(tab=="LevelsTab"))throw new Exception("rack "+tab+" "+bounds);
                }
            }
            press("Punch");press("Heavy");
            if(controls.Tone.Bass!=9 || controls.Tone.BassCenter(0)!=135)throw new Exception("desk punch");
            press("Auto");press("Full");w.UpdateLayout();
            if(!sliders["max"].IsVisible || sliders["bass"].IsVisible || controls.Tone.AutoMax!=6 || controls.Tone.Bass!=9)
                throw new Exception("automatic ceiling and manual memory");
            press("Flat");
            if(controls.Tone.AutoMax!=0)throw new Exception("automatic disabled");
            press("Heavy");press("Compare");
            if(sliders["max"].IsEnabled || controls.Tone.AutoMax!=9)throw new Exception("automatic bypass");
            press("Compare");press("Punch");
            press("Compare");press("LevelsTab");
            if(!controls.Compare || sliders["bass"].IsEnabled || sliders["warmth"].IsEnabled ||
               sliders["level"].IsEnabled || !sliders["trim"].IsEnabled || !sliders["cut"].IsEnabled)
                throw new Exception("bypass controls");
            press("Compare");press("BassTab");press("Full");
            if(!sliders["bass"].IsEnabled || controls.Tone.Bass!=6)throw new Exception("resume");
            press("Flat");press("Soft");
            if(controls.Tone.Bass!=0 || controls.Tone.BassCenter(0)!=95)throw new Exception("desk soft");
            var cut=Get<CheckBox>("CutOn");
            cut.IsChecked=false;cut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(sliders["cut"].IsEnabled || controls.Tone.CutEnabled)throw new Exception("low cut disabled");
            cut.IsChecked=true;cut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        [STAThread] public static int Main(string[] args){
            bool test=args.Contains("--check-ui");
            try {
                var app=new Application();
                using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml")){
                    var window=(Window)XamlReader.Load(stream);
                    window.MinWidth=Math.Min(window.MinWidth,test?890:SystemParameters.WorkArea.Width);
                    window.MinHeight=Math.Min(window.MinHeight,test?470:SystemParameters.WorkArea.Height);
                    window.Width=Math.Min(window.Width,SystemParameters.WorkArea.Width);
                    window.Height=Math.Min(window.Height,SystemParameters.WorkArea.Height);
                    var ui=new App(window,test);
                    if(!test && args.Contains("--youtube"))ui.Switch(true);
                    if(test) {
                        window.ShowInTaskbar=false;window.Opacity=0;
                        window.Loaded+=(s,e)=>{
                            if(!window.Title.Contains(BuildInfo.Number) || !ui.Get<TextBlock>("VersionLabel").Text.Contains(BuildInfo.Number))throw new Exception("version");
                            if(!ui.B("UpdateApp").IsVisible)throw new Exception("update button");
                            var mark=ui.Get<Image>("BrandMark");
                            if(!(mark.Source is DrawingImage) || !mark.IsVisible || mark.ActualWidth<32)throw new Exception("logo");
                            ui.Details(true);ui.profiles.SelectedIndex=1;ui.Switch(true);ui.Switch(false);
                            if(ui.controls.Tone.Cut!=80)throw new Exception("desk");
                            ui.Switch(true);
                            ui.CheckRack();
                            ui.browser.SelectedIndex=0;
                            if(ui.SelectedBrowser!="Chrome")throw new Exception("Chrome");
                            ui.browser.SelectedIndex=1;
                            if(ui.SelectedBrowser!="Edge" || !ui.B("Play").Content.ToString().Contains("YouTube"))throw new Exception("Edge");
                            ui.browser.SelectedIndex=2;
                            if(ui.SelectedBrowser!=null)throw new Exception("manual");
                            ui.Switch(false);
                            ui.sliders["cut"].Value=112;
                            ui.profiles.SelectedIndex=0;
                            if(ui.controls.Tone.Cut!=40 || ui.prefs.Desk.Cut!=112)throw new Exception("profiles");
                            ui.AddFiles(new[]{@"D:\demo.mp3",@"D:\เพลง.mp4",@"D:\skip.txt"});
                            ui.Get<TextBox>("Search").Text="เพลง";
                            if(ui.list.Items.Count!=1 || ui.queue.Count!=2)throw new Exception("search");
                            ui.Get<TextBox>("Search").Clear();
                            ui.Clear(true);ui.Details(false);window.UpdateLayout();
                            window.Close();
                        };
                    }
                    int result=app.Run(window);
                    if(ui.restartPath!=null){
                        var start=new System.Diagnostics.ProcessStartInfo(ui.restartPath,ui.live?"--youtube":""){
                            WorkingDirectory=Path.GetDirectoryName(ui.restartPath),UseShellExecute=false
                        };
                        try{System.Diagnostics.Process.Start(start);}
                        catch(Exception ex){MessageBox.Show("เปิดรุ่นใหม่ไม่ได้\n"+ui.restartPath+"\n"+ex.Message,"Sound Filter");return 1;}
                    }
                    return result;
                }
            } catch(Exception ex) {
                if(test)File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"check-error.txt"),ex.ToString());
                else MessageBox.Show(ex.Message,"Sound Filter");
                return 1;
            }
        }
    }
}
