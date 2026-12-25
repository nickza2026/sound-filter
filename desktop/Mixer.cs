using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SoundFilter {
    // Native slider semantics for keyboard and UI Automation, vertical drag for the dial.
    sealed class Dial : Slider {
        Point origin;
        double start;
        readonly Pen accent;
        static readonly Brush Face=new LinearGradientBrush(Color.FromRgb(96,114,132),Color.FromRgb(21,28,37),65);
        static readonly Pen Edge=new Pen(Brushes.Black,3),Mark=new Pen(Brushes.LightSlateGray,1.3);
        public Dial(Brush color){
            accent=new Pen(color,3){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            Width=Height=86;Cursor=Cursors.SizeNS;
            Template=new ControlTemplate(typeof(Slider)){VisualTree=new FrameworkElementFactory(typeof(Grid))};
            ToolTip="ลากขึ้นลง • ลูกศรปรับทีละขั้น • Home / End ไปสุดช่วง";
        }
        static Point Polar(double angle,double radius){
            double r=angle*Math.PI/180;
            return new Point(43+radius*Math.Sin(r),43-radius*Math.Cos(r));
        }
        protected override void OnRender(DrawingContext dc){
            var center=new Point(43,43);
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            double angle=-135+270*(Value-Minimum)/(Maximum-Minimum);
            double zero=-135+270*(Math.Max(Minimum,0)-Minimum)/(Maximum-Minimum);
            for(int i=0;i<=30;i++){
                double a=-135+i*9;
                dc.DrawLine(Mark,Polar(a,38),Polar(a,i%5==0?43:40));
            }
            var arc=new StreamGeometry();
            using(var g=arc.Open()){
                g.BeginFigure(Polar(zero,34),false,false);
                g.ArcTo(Polar(angle,34),new Size(34,34),0,Math.Abs(angle-zero)>180,
                    angle>zero?SweepDirection.Clockwise:SweepDirection.Counterclockwise,true,false);
            }
            dc.DrawGeometry(null,accent,arc);
            dc.DrawEllipse(Face,Edge,center,28,28);
            dc.DrawEllipse(null,Mark,center,24,24);
            dc.DrawLine(accent,Polar(angle,15),Polar(angle,26));
        }
        protected override void OnValueChanged(double oldValue,double newValue){
            base.OnValueChanged(oldValue,newValue);InvalidateVisual();
        }
        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e){
            Focus();origin=e.GetPosition(this);start=Value;CaptureMouse();e.Handled=true;
        }
        protected override void OnMouseMove(MouseEventArgs e){
            if(!IsMouseCaptured)return;
            double delta=(origin.Y-e.GetPosition(this).Y)*(Maximum-Minimum)/150;
            Value=Dsp.Clamp(start+Math.Round(delta/SmallChange)*SmallChange,Minimum,Maximum);
        }
        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e){
            if(IsMouseCaptured)ReleaseMouseCapture();e.Handled=true;
        }
    }

    sealed partial class App {
        readonly Brush blue=ColorOf("#88C7FF"),violet=ColorOf("#C2A5FF");
        void AddDial(string host,string key,string label,Brush ink,double lo,double hi,double step,Action<double> assign){
            var box=Get<StackPanel>(host);
            var dial=new Dial(ink){Minimum=lo,Maximum=hi,TickFrequency=step,IsSnapToTickEnabled=true,SmallChange=step,LargeChange=step*5,
                FocusVisualStyle=(Style)w.FindResource("FocusRing")};
            AutomationProperties.SetName(dial,label+(key=="cut"?" Hz":" dB"));
            var value=new TextBlock{TextAlignment=TextAlignment.Center,Foreground=ink,FontSize=17,FontWeight=FontWeights.Bold};
            box.Children.Add(new TextBlock{Text=label,TextAlignment=TextAlignment.Center,FontWeight=FontWeights.SemiBold});
            box.Children.Add(dial);box.Children.Add(value);sliders.Add(key,dial);
            Action refresh=()=>value.Text=key=="cut"?dial.Value+" Hz":dial.Value.ToString("+0.0;-0.0;0.0")+" dB";
            dial.ValueChanged+=(s,e)=>{refresh();if(!loading){assign(dial.Value);Publish();}};
            refresh();
        }
        readonly System.Collections.Generic.List<Action> syncHz=new System.Collections.Generic.List<Action>();
        StackPanel clarityHzRow;
        void AddHz(string host,string name,int lo,int hi,Func<int> get,Action<int> set){
            var panel=Get<StackPanel>(host);
            var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,3,0,0)};
            if(host=="Clarity")clarityHzRow=row;
            var field=new TextBox{Width=48,Height=27,FontSize=14,Background=Ink,Foreground=Brushes.White,
                BorderBrush=Line,TextAlignment=TextAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,ToolTip=lo+" – "+hi+" Hz"};
            AutomationProperties.SetName(field,name+" Hz");
            Action refresh=()=>field.Text=get().ToString();
            syncHz.Add(refresh);
            Action<int> commit=n=>{
                n=Math.Max(lo,Math.Min(hi,n));
                if(n!=get()){set(n);Publish();}
                refresh();
            };
            Action accept=()=>{
                int n;
                if(int.TryParse(field.Text,out n))commit(n);else refresh();
            };
            field.LostKeyboardFocus+=(s,e)=>accept();
            field.PreviewKeyDown+=(s,e)=>{
                switch(e.Key){
                    case Key.Enter:accept();field.SelectAll();break;
                    case Key.Escape:refresh();field.SelectAll();break;
                    case Key.Up:commit(get()+1);break;
                    case Key.Down:commit(get()-1);break;
                    default:return;
                }
                e.Handled=true;
            };
            Func<int,Button> step=delta=>{
                var b=new Button{Content=delta>0?"+":"−",Width=28,Height=27,Padding=new Thickness(0)};
                AutomationProperties.SetName(b,(delta>0?"เพิ่ม":"ลด")+name+" 1 Hz");
                b.Click+=(s,e)=>commit(get()+delta);return b;
            };
            row.Children.Add(step(-1));row.Children.Add(field);
            row.Children.Add(new TextBlock{Text="Hz",Margin=new Thickness(3,0,5,0),FontSize=12});
            row.Children.Add(step(1));panel.Children.Add(row);
        }
        readonly Line[] bands=new Line[AutoEq.Hz.Length];
        int selectedBand=17,hoverBand=-1,highlightedBand=-1;
        readonly Brush highlight=new SolidColorBrush(Color.FromArgb(52,80,180,255));
        void BandTitle(){
            var title=Get<TextBlock>("GraphTitle");
            Tone t=controls.Tone;
            bool playing=audio!=null && !audio.Paused && audio.Processor.PeakIn>.0001;
            int index=title.IsKeyboardFocused?selectedBand:hoverBand;
            string state=controls.Compare?"เทียบเสียง":t.Balance==0?"ปิด":!playing?"รอเสียง":"";
            string label="Auto EQ 31 ย่าน  ·  "+(t.Balance>0 && !controls.Compare?t.Balance+"%  ":"");
            if(index>=0){
                label+="  "+AutoEq.Hz[index].ToString("0.#")+" Hz   "+
                    (state!=""?state:audio.Processor.EqGain(index).ToString("+0.00;-0.00;0.00")+" dB");
                if(title.IsKeyboardFocused)label+="   ← →";
            }else{
                label+=(state!=""?state:"แท่งฟ้า")+(t.ClarityEnabled && !controls.Compare?"     เส้นประ · เพดานความชัด":"");
            }
            title.Text=label;
            if(index==highlightedBand)return;
            if(highlightedBand>=0)((Canvas)bands[highlightedBand].Parent).Background=Brushes.Transparent;
            if(index>=0)((Canvas)bands[index].Parent).Background=highlight;
            highlightedBand=index;
        }
        void ConfigureMixer(){
            var graph=Get<Canvas>("EqBands");
            var title=Get<TextBlock>("GraphTitle");
            title.GotKeyboardFocus+=(s,e)=>BandTitle();
            title.LostKeyboardFocus+=(s,e)=>BandTitle();
            title.KeyDown+=(s,e)=>{
                if(e.Key==Key.Left)selectedBand=Math.Max(0,selectedBand-1);
                else if(e.Key==Key.Right)selectedBand=Math.Min(bands.Length-1,selectedBand+1);
                else if(e.Key==Key.Home)selectedBand=0;
                else if(e.Key==Key.End)selectedBand=bands.Length-1;
                else return;
                e.Handled=true;BandTitle();
            };
            graph.MouseLeave+=(s,e)=>{hoverBand=-1;BandTitle();};
            for(int i=0;i<bands.Length;i++){
                int band=i;
                var hit=new Canvas {Width=22,Height=80,Background=Brushes.Transparent};
                Canvas.SetLeft(hit,640*Math.Log10(AutoEq.Hz[i]/20)/3-10.5);
                bands[i]=new Line {X1=10.5,X2=10.5,Y1=40,Y2=40,Stroke=Brushes.DeepSkyBlue,StrokeThickness=13};
                hit.Children.Add(bands[i]);graph.Children.Add(hit);
                hit.MouseEnter+=(s,e)=>{hoverBand=band;BandTitle();};
            }
            AddDial("AutoBassSettings","max","เบสสูงสุด",Green,0,12,.5,v=>prefs.Current.AutoMax=v);
            AddDial("BassSettings","bass","ระดับเบส",Green,-6,12,.5,v=>prefs.Current.Bass=v);
            AddDial("CutSettings","cut","ตัดเสียงต่ำ",blue,20,150,1,v=>prefs.Current.Cut=(int)v);
            AddDial("Warmth","warmth","ความอิ่ม",violet,-3,2,.5,v=>prefs.Current.Warmth=v);
            AddDial("Clarity","clarity","ความชัดสูงสุด",Amber,0,5,.5,v=>prefs.Current.ClarityMax=v);
            AddHz("CutSettings","จุดตัดต่ำ",20,150,()=>prefs.Current.Cut,n=>sliders["cut"].Value=n);
            AddHz("BassHzEdit","จุดเน้นเบส",40,220,()=>(int)controls.Tone.BassCenter(0,false),n=>{
                if(prefs.Current.BassMode==1)prefs.Current.SoftHz=n;else prefs.Current.PunchHz=n;
            });
            AddHz("Warmth","ความถี่ความอิ่ม",120,600,()=>prefs.Current.WarmthHz,n=>prefs.Current.WarmthHz=n);
            AddHz("Clarity","ความถี่ความชัด",1500,5500,()=>prefs.Current.ClarityHz,n=>prefs.Current.ClarityHz=n);
            Click("ClearVoice",()=>{prefs.Current.ClarityEnabled=!prefs.Current.ClarityEnabled;Publish();});
            Click("SaveTone",()=>{
                if(checkOnly)return;
                var previous=prefs.Small?prefs.DeskDefault:prefs.OutdoorDefault;
                if(prefs.Small)prefs.DeskDefault=prefs.Desk.Copy();else prefs.OutdoorDefault=prefs.Outdoor.Copy();
                try{prefs.Save();Status("บันทึกค่าตั้งต้นของชุดลำโพงนี้แล้ว • กดคืนค่าเพื่อเรียกใช้");}
                catch(Exception ex){
                    if(prefs.Small)prefs.DeskDefault=previous;else prefs.OutdoorDefault=previous;
                    Status("บันทึกไม่ได้ • "+ex.Message);
                }
            });
        }
        // Response of the four mixer controls, excluding level, dynamic EQ and limiter.
        static double Bell(double f,double center,double gain,double q){
            double u=f/center,a=Math.Pow(1-u*u,2),k=u*u/(q*q),g=Math.Pow(10,gain/20);
            return 10*Math.Log10((a+k*g)/(a+k/g));
        }
        void RenderCurve(double center,double bass,double clarity){
            Tone t=controls.Tone;
            bool bypass=controls.Compare;
            BandTitle();
            bool active=!bypass && t.Balance>0 && audio!=null && !audio.Paused && audio.Processor.PeakIn>.0001;
            for(int i=0;i<bands.Length;i++){
                double db=active?audio.Processor.EqGain(i):0;
                bands[i].Y2=40-3*Math.Round(db,2);
            }
            bool show=t.ClarityEnabled&&!bypass;
            Text("AppliedClarity",!show?"ปิด":audio==null || audio.Paused || audio.Processor.PeakIn<.0001?"รอเสียง":
                clarity.ToString("+0.0;-0.0;0.0")+" dB");
            var line=new PointCollection(161);
            var limit=new PointCollection(161);
            double rate=audio==null?48000:audio.Processor.WaveFormat.SampleRate;
            Func<double,double> warp=hz=>Math.Tan(Math.PI*hz/rate);
            double cut=warp(t.Cut),low=warp(center),warm=warp(t.WarmthHz),high=warp(t.ClarityHz);
            for(int i=0;i<=160;i++){
                double f=warp(20*Math.Pow(1000,i/160.0));
                double d=t.CutEnabled?-10*Math.Log10(1+Math.Pow(cut/f,4)):0;
                if(!bypass)d+=Bell(f,low,bass,t.BassMode==0?1.25:.95)+Bell(f,warm,t.Warmth,.95);
                if(show)limit.Add(new Point(i*4,40-3*(d+Bell(f,high,t.ClarityMax,.9))));
                line.Add(new Point(i*4,40-3*(d+(show?Bell(f,high,clarity,.9):0))));
            }
            Get<Polyline>("Curve").Points=line;Get<Polyline>("Ceiling").Points=limit;
        }
    }
}
