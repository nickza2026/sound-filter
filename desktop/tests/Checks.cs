using System;
using System.IO;
using NAudio.Wave;
using SoundFilter;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

class ToneSource: ISampleProvider {
    public WaveFormat WaveFormat {get;private set;}
    int at,total;
    public double volume,freq,mid;
    public bool invertBass;
    public ToneSource(int rate,int frames,double amplitude,double hz,double midTone=0){
        WaveFormat=WaveFormat.CreateIeeeFloatWaveFormat(rate,2);
        total=frames*2;volume=amplitude;freq=hz;mid=midTone;
    }
    public int Read(float[] x,int offset,int count){
        int n=Math.Min(total-at,count);
        for(int i=0;i<n;i++,at++){
            double t=2*Math.PI*(at/2)/WaveFormat.SampleRate;
            x[offset+i]=(float)((invertBass && (at&1)==1?-volume:volume)*Math.Sin(freq*t)+(mid==0?0:mid*Math.Sin(1000*t)));
        }
        return n;
    }
}
partial class Checks {
    static int passed=0;
    static void Check(bool pass,string name) {
        if(!pass) throw new Exception(name);
        Console.WriteLine("PASS "+name);passed++;
    }
    static double Run(int rate,Controls c,double volume,double freq,int frames) {
        var p=new Dsp(new ToneSource(rate,frames,volume,freq),c);
        var buffer=new float[1004];
        int read,count=0,n=0; double ss=0,peak=0;
        while((read=p.Read(buffer,2,1000))>0){
            for(int i=2;i<read+2;i+=2) {
                if(buffer[i]!=buffer[i+1])throw new Exception("stereo");
                peak=Math.Max(peak,Math.Abs(buffer[i]));
                if(count>=frames/2){ss+=buffer[i]*buffer[i];n++;}
                count++;
            }
        }
        if(count!=frames || peak>.794329 || double.IsNaN(peak))throw new Exception("length/ceiling");
        return Math.Sqrt(ss/n);
    }
    // Measure one frequency in the final second, including both phase components.
    static double Band(int rate,Controls c,int hz,double level,double mid) {
        var dsp=new Dsp(new ToneSource(rate,rate*3,level,hz,mid),c);
        var buffer=new float[2048];
        int count=0,n; double sine=0,cosine=0;
        while((n=dsp.Read(buffer,0,buffer.Length))>0){
            for(int i=0;i<n;i+=2,count++) {
                if(Math.Abs(buffer[i])>.794329 || buffer[i]!=buffer[i+1])throw new Exception("stereo peak");
                if(count<rate*2)continue;
                double w=2*Math.PI*hz*count/rate;
                sine+=buffer[i]*Math.Sin(w);cosine+=buffer[i]*Math.Cos(w);
            }
        }
        return 20*Math.Log10(2*Math.Sqrt(sine*sine+cosine*cosine)/rate);
    }
    static void LiveChanges(int rate){
        var c=new Controls {Volume=100,Tone=new Tone {Level=0,Balance=0,BassMode=2,Trim=0}};
        var dsp=new Dsp(new ToneSource(rate,rate*5,.03,85),c);
        var audio=new float[rate*2];
        double flat=0;
        foreach(int setting in new[]{0,6,9,0,9}){
            // Publish a new snapshot, then toggle compare on and back off without reopening input.
            if(flat!=0 && setting==0)c.Compare=true;
            else {
                c.Compare=false;
                var next=c.Tone.Copy();next.Bass=setting;c.Tone=next;
            }
            if(dsp.Read(audio,0,audio.Length)!=audio.Length)throw new Exception("continuous playback");
            double energy=0;
            for(int i=rate;i<audio.Length;i+=2)energy+=audio[i]*audio[i];
            if(flat==0)flat=energy;
            if(Math.Abs(10*Math.Log10(energy/flat)-setting)>.05)throw new Exception("live gain "+setting);
        }
        Check(true,"same stream 0/6/9 dB and compare on/off "+rate);
    }
    static double Component(float[] data,int rate,int hz){
        double sine=0,cosine=0;
        for(int i=0;i<rate;i++){
            double w=2*Math.PI*hz*i/rate;
            sine+=data[i*2]*Math.Sin(w);cosine+=data[i*2]*Math.Cos(w);
        }
        return 2*Math.Sqrt(sine*sine+cosine*cosine)/rate;
    }
    static void Automatic(int rate,bool desk){
        var tone=new Tone {Small=desk,Cut=desk?55:40,Level=0,Balance=0,Trim=0,Bass=12};
        var c=new Controls {Volume=100,Tone=tone};
        int hz=desk?95:55;
        var input=new ToneSource(rate,rate*45,.02,hz,.10){invertBass=true};
        var dsp=new Dsp(input,c);
        var data=new float[rate*2];
        Func<int,double> listen=seconds=>{
            for(int j=0;j<seconds;j++){
                if(dsp.Read(data,0,data.Length)!=data.Length)throw new Exception("auto stream");
                foreach(float sample in data)if(float.IsNaN(sample) || Math.Abs(sample)>.794329)throw new Exception("auto peak");
            }
            return dsp.BassGain;
        };
        string tag=rate+" "+(desk?"desktop":"PA");
        tone.AutoMax=0;
        listen(1);
        double flat=Component(data,rate,hz);
        tone.AutoMax=9;
        double thin=listen(6);
        double measured=20*Math.Log10(Component(data,rate,hz)/flat);
        Check(thin>8.6 && thin<=9 && Math.Abs(measured-thin)<.3 && Math.Abs(Component(data,rate,1000)-.1)<.002,
            "auto thin opposite polarity, mid preserved "+tag+" measured "+measured.ToString("F2"));
        input.volume=.38;
        double heavy=listen(2);
        Check(heavy<0 && heavy>=-4,"auto heavy "+tag+" "+heavy.ToString("F2"));
        input.volume=.1;
        double normal=listen(8);
        Check(normal>2 && normal<4.8,"auto balanced "+tag+" "+normal.ToString("F2"));
        input.volume=.02;
        tone.AutoMax=6;
        double capped=listen(6);
        Check(capped>5.5 && capped<=6.01,"auto recovery and ceiling "+tag);
        c.Compare=true;
        Check(Math.Abs(listen(2))<.02 && Math.Abs(Component(data,rate,hz)/flat-1)<.03,"auto bypass "+tag);
        c.Compare=false;
        input.mid=input.volume=0;
        Check(Math.Abs(listen(2))<.02,"auto silence reset "+tag);
        input.mid=.1;
        Check(Math.Abs(listen(3))<.1,"auto mid only "+tag);
        input.volume=.95;input.mid=.6;
        listen(2);
        Check(dsp.Reduction>0,"loud auto limiter "+tag);
        tone.Cut=150;tone.AutoMax=12;input.freq=165;input.volume=.02;input.mid=.1;
        listen(9);
        Check(dsp.BassHz>160 && dsp.BassGain<=5.7,"high cut vocal protection "+tag);
    }
    static void Mixer(int rate){
        var t=new Tone {Level=0,Trim=0,BassMode=1,SoftHz=69,PunchHz=102};
        var c=new Controls {Tone=t,Volume=100};
        foreach(int balance in new[]{0,65}){
            t.Balance=balance;t.ClarityEnabled=false;
            double flat=Band(rate,c,3200,.015,.12);
            t.ClarityEnabled=true;
            double gain=Band(rate,c,3200,.015,.12)-flat;
            Check(gain>1.8 && gain<=3.01,"adaptive clarity for dull mix "+rate+" EQ "+balance+" gain "+gain);
            double bright=Band(rate,c,3200,.12,.03);
            t.ClarityEnabled=false;
            Check(Math.Abs(bright-Band(rate,c,3200,.12,.03))<.05,"no extra clarity on bright signal");
        }
        t.Balance=0;t.ClarityEnabled=true;t.ClarityHz=3701;
        c.Compare=true;
        double dry=Band(rate,c,3701,.015,.12);
        c.Compare=false;
        Check(Band(rate,c,3701,.015,.12)-dry>1.8,"clarity frequency and bypass");
        t.ClarityMax=0;
        Check(Math.Abs(Band(rate,c,3701,.015,.12)-dry)<.05,"zero clarity ceiling");
        foreach(int mode in new[]{1,2}){
            t.SelectMode(mode);int hz=mode==1?69:102;
            t.Bass=0;double baseline=Band(rate,c,hz,.03,0);t.Bass=6;
            Check(Math.Abs(Band(rate,c,hz,.03,0)-baseline-6)<.05,"manual center "+hz);
        }
        t.WarmthHz=311;t.Bass=0;
        double neutral=Band(rate,c,311,.03,0);t.Warmth=2;
        Check(Math.Abs(Band(rate,c,311,.03,0)-neutral-2)<.05,"warmth center");
    }
    static void UserEq(int rate){
        Mixer(rate);
        Automatic(rate,false);Automatic(rate,true);
        LiveChanges(rate);
        var c=new Controls {Volume=100};
        foreach(bool desk in new[]{false,true})foreach(int mode in new[]{1,2}){
            var t=c.Tone=desk?Tone.Desk():new Tone();
            t.BassMode=mode;t.Level=0;t.Trim=0;t.Warmth=0;
            int hz=desk?(mode==1?95:135):(mode==1?55:85);
            t.Bass=0;
            double baseline=Band(rate,c,hz,.005,.15);
            t.Bass=9;
            double gain=Band(rate,c,hz,.005,.15)-baseline;
            Check(Math.Abs(gain-9)<.05,"weak bass with auto EQ "+rate+" "+hz+" Hz "+gain.ToString("F2")+" dB");
            t.Balance=0;t.Bass=0;
            baseline=Band(rate,c,hz,.03,.15);
            foreach(int db in new[]{-6,3,6,9,12}){
                t.Bass=db;
                double delta=Band(rate,c,hz,.03,.15)-baseline;
                if(Math.Abs(delta-db)>.05)throw new Exception("manual bass gain "+delta);
            }
            Check(Run(rate,c,.95,hz,rate*2)>.4,"manual steps and max bass limiter "+hz);
            c.Compare=true;
            Check(Math.Abs(Band(rate,c,hz,.03,.15)-baseline)<.05,"bypass manual EQ "+hz);
            c.Compare=false;
        }
        var tone=c.Tone=new Tone {Level=0,Balance=0,BassMode=2,Trim=0,Cut=120};
        double flat=Run(rate,c,.002,162,rate*2);
        tone.Bass=9;
        Check(Math.Abs(20*Math.Log10(Run(rate,c,.002,162,rate*2)/flat)-9)<.05,"high cut shifts boost above 120 Hz at quiet input");
        Check(Run(rate,c,.2,20,rate*2)<.005,"subsonic cut retained");
        tone.Cut=40;
        Check(Run(rate,c,.01,1000,rate*2)<.0072,"midrange preserved");
        tone.Bass=0;
        double neutral=Run(rate,c,.002,175,rate*2);
        tone.Warmth=2;
        Check(Math.Abs(20*Math.Log10(Run(rate,c,.002,175,rate*2)/neutral)-2)<.05,"warmth independent of auto EQ");
    }
    static void FileCheck(string path){
        WaveStream stream;
        var src=Playback.Decode(path,0,out stream);
        using(stream) {
            var p=new Dsp(src,new Controls());
            var buffer=new float[2048];
            int n,count=0;double peak=0;
            while((n=p.Read(buffer,0,buffer.Length))>0){
                count+=n;for(int i=0;i<n;i++)peak=Math.Max(peak,Math.Abs(buffer[i]));
            }
            double seconds=(double)count/2/src.WaveFormat.SampleRate;
            Check(peak>.001 && peak<.795 && Math.Abs(seconds-stream.TotalTime.TotalSeconds)<.3,Path.GetExtension(path)+" decode and DSP");
        }
        src=Playback.Decode(path,2,out stream);
        using(stream){
            var buffer=new float[1024];int total=0,n;
            while((n=src.Read(buffer,0,buffer.Length))>0)total+=n;
            double seconds=(double)total/2/src.WaveFormat.SampleRate;
            Check(Math.Abs(seconds+2-stream.TotalTime.TotalSeconds)<.35,Path.GetExtension(path)+" seek");
        }
    }
    static void VideoCheck(string path) {
        var loop=new DispatcherFrame();
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(25) };
        var watch=System.Diagnostics.Stopwatch.StartNew();
        WriteableBitmap bitmap=null;
        string error=null;
        int count=0;
        int last=0;
        using(var video=new Video(path,0,frame=>bitmap=frame,reason=>error=reason)){
            timer.Tick+=(s,e)=>{
                double time=watch.Elapsed.TotalSeconds;
                video.Sync(time);
                if(bitmap!=null){
                    byte[] pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
                    bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
                    int hash=0;
                    for(int i=0;i<pixels.Length;i+=113) hash=unchecked(hash*31+pixels[i]);
                    if(hash!=last)count++;
                    last=hash;
                }
                if(error!=null || time>6 || count>=8)loop.Continue=false;
            };
            timer.Start();Dispatcher.PushFrame(loop);timer.Stop();
        }
        Check(error==null && bitmap!=null && count>=8,"MP4 changing video frames "+count+" "+error);
    }
    [STAThread] static int Main(string[] args) {
        try {return RunChecks(args);} catch(Exception e){ Console.Error.WriteLine(e);return 1; }
    }
    sealed class TestPolicy : IAppAudioPolicy {
        public string[] Values={null,"speaker"};
        public int Reject=-1;
        public int Writes;
        public string Read(int pid,int role){return Values[role];}
        public void Write(int pid,int role,string value){
            Writes++;
            if(role==Reject)throw new IOException("blocked");
            Values[role]=value;
        }
    }
    static void Routing(){
        var a=new AudioDevice(3,"speaker","id-A");
        var other=new AudioDevice(0,"speaker","id-B");
        var devices=new[]{other,a};
        Check(AudioDevice.Match(devices,"id-A","old name")==a,"endpoint reordered and renamed");
        Check(AudioDevice.Match(devices,"missing","speaker")==null,"do not guess if endpoint disappears");
        Check(AudioDevice.Match(devices,null,"speaker")==null,"duplicate truncated names");
        Check(AudioDevice.Match(new[]{a},null,"speaker")==a,"legacy unique name");
        var cable=new AudioDevice(7,"CABLE Output (VB-Audio Virtual","capture");
        var target=AudioDevice.BrowserDestination(cable,new[]{
            new AudioDevice(6,"CABLE In 16ch (VB-Audio","16ch"),
            new AudioDevice(9,"CABLE Input (VB-Audio Virtual","stereo")});
        Check(target=="stereo","standard VB-CABLE selected instead of 16ch");
        string dir=Path.Combine(Path.GetTempPath(),"SoundFilter-route-"+Guid.NewGuid().ToString("N"));
        var policy=new TestPolicy();
        var route=new BrowserRoute(dir);
        try{
            foreach(string name in new[]{"Chrome","Edge"}){
                route.Begin(policy,1,name,"cable");
                Check(route.Active && policy.Values[0]=="cable" && policy.Values[1]=="cable",name+" both media roles");
                route.Restore(policy,(p,browser)=>{if(browser!=name)throw new Exception("wrong browser");return 2;});
                Check(!route.Pending && !route.Active && policy.Values[0]==null && policy.Values[1]=="speaker",name+" restore default + explicit");
            }
            policy.Reject=1;
            try{route.Begin(policy,1,"Chrome","cable");}catch(IOException){}
            Check(!route.Active && !route.Pending && policy.Values[0]==null && policy.Values[1]=="speaker","partial failure rolls back");
            policy.Reject=-1;
            route.Begin(policy,1,"Edge","cable");
            policy.Values[1]="manual";
            route.Restore(policy,(p,b)=>1);
            Check(policy.Values[0]==null && policy.Values[1]=="manual","do not overwrite user changes");
            route.Begin(policy,1,"Edge","cable");
            try{route.Restore(policy,(p,b)=>{throw new IOException("closed");});}catch(IOException){}
            Check(route.Pending,"browser closed before app");
            var next=new BrowserRoute(dir);
            next.Restore(policy,(p,b)=>b=="Edge"?3:0);
            Check(!next.Pending && policy.Values[0]==null && policy.Values[1]=="manual","retry pending restore on restart");
            route.Begin(policy,1,"Chrome","cable","portable-chrome");
            try{route.RestoreUsing(snapshot=>{
                if(snapshot.Image!="portable-chrome" || snapshot.ProcessId!=1)throw new Exception("identity");
                throw new IOException("policy activation failed");
            });}catch(IOException){}
            Check(route.Pending && !route.Active,"recovery remains possible after policy failure");
            next.Restore(policy,(p,browser)=>3);
            Check(!next.Pending && policy.Values[0]==null,"restore after activation failure");
            policy.Values[0]=policy.Values[1]="cable";policy.Writes=0;
            route.Begin(policy,1,"Chrome","cable");
            route.Restore(policy,(p,b)=>1);
            Check(policy.Writes==0,"already routed unchanged");
        }finally{
            if(!route.Active && !route.Pending){
                File.Delete(Path.Combine(dir,"route.lock"));Directory.Delete(dir);
            }
        }
    }
    static void EqAndVocals(int rate){
        var t=new Tone {Level=0,Trim=0,BassMode=2,CutEnabled=false,ClarityEnabled=false,Balance=100};
        var c=new Controls {Tone=t,Volume=100};
        Check(AutoEq.Hz.Length==31 && AutoEq.Hz[0]==20 && AutoEq.Hz[30]==20000,"31 band centers");
        var data=new float[rate*2];
        double min=0,max=-20;
        for(int i=0;i<AutoEq.Hz.Length;i++){
            double hz=AutoEq.Hz[i];
            if(i>0 && hz<=AutoEq.Hz[i-1])throw new Exception("frequency order");
            var dsp=new Dsp(new ToneSource(rate,rate*2,.1,hz),c);
            dsp.Read(data,0,data.Length);dsp.Read(data,0,data.Length);
            double power=0;
            for(int j=rate;j<data.Length;j++)power+=data[j]*data[j];
            double db=10*Math.Log10(power/rate/.005);
            if(!(dsp.EqGain(i)<-.25 && dsp.EqGain(i)>=-3.001 && db<-.2 && db>-5))
                throw new Exception("EQ 31 "+hz+" Hz "+dsp.EqGain(i)+" measured "+db);
            min=Math.Min(db,min);max=Math.Max(db,max);
        }
        Check(true,"31 measured peaks "+rate+" Hz "+min.ToString("F2")+" to "+max.ToString("F2")+" dB");
        var dip=new Dsp(new ToneSource(rate,rate*2,.1,1600,.1),c);
        dip.Read(data,0,data.Length);dip.Read(data,0,data.Length);
        Check(dip.EqGain(18)>0 && dip.EqGain(18)<=2,"31 local dip between 1 and 1.6 kHz "+rate);
        var source=new ToneSource(rate,rate*5,.15,1000){invertBass=true};
        var live=new Dsp(source,c);
        live.Read(data,0,data.Length);
        Check(live.EqGain(17)<-1,"31 stereo power");
        c.Compare=true;live.Read(data,0,data.Length);
        Check(live.EqGain(17)==0,"31 comparison releases gain");
        c.Compare=false;live.Read(data,0,data.Length);
        t.Balance=0;live.Read(data,0,data.Length);
        Check(live.EqGain(17)==0,"31 disabled releases gain");
        double dry=Band(rate,c,1000,.1,0);
        t.VocalReduction=60;
        double partly=Band(rate,c,1000,.1,0)-dry;
        t.VocalReduction=100;
        double full=Band(rate,c,1000,.1,0)-dry;
        double bass=Band(rate,c,75,.1,0)+20;
        Check(Math.Abs(dry+20)<.01 && partly<-4 && partly>full && full<-12 && Math.Abs(bass)<.65,
            "vocal center "+rate+" Hz 60% "+partly.ToString("F2")+" dB 100% "+full.ToString("F2")+" dB bass "+bass.ToString("F2")+" dB");
        live.Read(data,0,data.Length);
        for(int j=0;j<data.Length;j+=2)
            if(data[j]!=-data[j+1] || Math.Abs(data[j]-.15*Math.Sin(Math.PI*1000*j/rate))>1e-5)
                throw new Exception("vocal side changed");
        c.Compare=true;
        Check(Math.Abs(Band(rate,c,1000,.1,0)-dry)<.001,"vocal side and comparison");
        var centered=new Dsp(new ToneSource(rate,rate*2,.1,1000),c);
        c.Compare=false;centered.Read(data,0,data.Length);
        t.VocalReduction=0;centered.Read(data,0,data.Length);
        for(int j=rate;j<data.Length;j+=2)
            if(Math.Abs(data[j]-.1*Math.Sin(Math.PI*1000*j/rate))>1e-5)throw new Exception("vocal release");
        Check(true,"vocal zero restores dry mid");
        t.VocalReduction=100;
        c.Compare=false;t.Balance=100;t.CutEnabled=true;t.Cut=100;
        var cut=new Dsp(new ToneSource(rate,rate,.2,50),c);cut.Read(data,0,data.Length);
        Check(cut.EqGain(4)==0 && Run(rate,c,5,1000,rate*2)>.1,"31 Low Cut and vocal limiter");
        Check(Run(rate,c,0,0,rate)==0,"31 and vocal silence");
    }
    // Exercise the same filter state through brief peaks, overload, threshold
    // crossings, recovery and a track boundary. The two channels are opposite.
    static void SmoothHighs(int rate,bool treble){
        const int frames=128;
        int band=treble?25:22;
        int[] hz=treble?new[]{5000,6300,8000,10000}:new[]{2000,2500,3150,4000};
        var eq=new AutoEq(rate,frames);
        var tone=new Tone {Balance=100,ClarityEnabled=false};
        float[] block=new float[2*frames],last=new float[rate*2];
        int time=0;
        bool bypass=false;
        double maxStep=0,maxCutStep=0;
        Func<double> depth=()=>treble?eq.TrebleCut:eq.UpperCut;
        Action<double,double,double> feed=(seconds,mid,high)=>{
            int blocks=(int)Math.Ceiling(seconds*rate/frames);
            int start=blocks*frames-rate;
            for(int b=0;b<blocks;b++){
                double energy=0,prior=eq.GainDb(band),before=depth();
                for(int i=0;i<frames;i++,time++){
                    double w=2*Math.PI*time/rate;
                    double x=mid*(Math.Sin(w*1000)+.7*Math.Sin(w*75));
                    foreach(int f in hz)x+=high*Math.Sin(w*f);
                    block[2*i]=(float)x;block[2*i+1]=(float)-x;energy+=x*x;
                }
                eq.Process(block,tone,bypass,energy/frames);
                maxStep=Math.Max(maxStep,Math.Abs(eq.GainDb(band)-prior));
                maxCutStep=Math.Max(maxCutStep,Math.Abs(depth()-before));
                for(int i=0;i<frames;i++){
                    if(block[2*i]!=-block[2*i+1])throw new Exception("stereo image");
                    int j=b*frames+i-start;
                    if(j>=0 && start>=0) last[2*j]=block[2*i];
                }
            }
        };
        string tag="smooth highs "+rate+" "+AutoEq.Hz[band]+" Hz ";
        feed(.6,.06,.01);feed(.07,.06,.11);feed(.65,.06,.01);
        Check(depth()==0,tag+"short burst ignored");
        feed(3,.04,.075);
        double actual=20*Math.Log10(Component(last,rate,(int)AutoEq.Hz[band])/.075);
        double full=depth();
        Check(full>1.25 && full<=1.6 && actual< -1.3 && actual> -4 && (treble?eq.UpperCut:eq.TrebleCut)<.1,
            tag+"sustained "+actual.ToString("F2")+" dB");
        Check(maxStep<.025 && maxCutStep<.09,tag+"max band step "+maxStep.ToString("F4")+" dB");
        feed(.38,.06,.01);
        Check(Math.Abs(depth()-full)<.01,tag+"holds through a brief gap");
        double prev=depth();
        for(int i=0;i<26;i++){
            feed(.10,.06,i%2==0?.029:.038);
            if(depth()>prev+.001 || prev-depth()>.10)throw new Exception(tag+"threshold flutter");
            prev=depth();
        }
        Check(prev>0 && prev<full-.3,tag+"gradual recovery");
        feed(1,0,0);feed(.55,0,.0001);
        Check(depth()==0,tag+"silence and noise floor");
        feed(1.2,.04,.075);bypass=true;feed(.5,.04,.075);
        Check(depth()==0 && eq.GainDb(band)==0,tag+"compare");
        bypass=false;feed(1,.04,.075);tone.Balance=0;feed(.5,.04,.075);
        Check(depth()==0 && eq.GainDb(band)==0,tag+"zero strength");
        tone.Balance=50;
        feed(3,.04,.075);
        double half=20*Math.Log10(Component(last,rate,(int)AutoEq.Hz[band])/.075);
        Check(half<-.65 && half>actual && Math.Abs(half-actual*.5)<.25,tag+"50% measured "+half.ToString("F2")+" dB");
        // Keep crossing the entry threshold, then measure the actual ramped band
        // at each 100 ms boundary rather than only checking the detector state.
        double gain=eq.GainDb(band),travel=0;
        for(int i=0;i<40;i++){
            feed(.1,.06,i%2==0?.029:.038);
            double current=eq.GainDb(band);
            travel+=Math.Abs(current-gain);
            if(Math.Abs(current-gain)>.10)throw new Exception(tag+"abrupt recovery");
            gain=current;
        }
        Check(travel<1.1,tag+"threshold gain travel "+travel.ToString("F3")+" dB over 4 s");
    }
    static void ClarityAfterTreble(int rate){
        var c=new Controls {Volume=100,Tone=new Tone {Balance=50,Level=0,Trim=0,BassMode=1,
            ClarityEnabled=true,ClarityHz=3200,ClarityMax=4}};
        var source=new ToneSource(rate,rate*15,.23,10000,.05);
        var dsp=new Dsp(source,c);
        var block=new float[256];
        for(int n=0;n<rate*4;n+=128)dsp.Read(block,0,block.Length);
        Check(dsp.ClarityGain<.1,"smooth highs hold clarity on bright mix "+rate);
        source.freq=3200;source.volume=.00625;
        double previous=dsp.ClarityGain,step=0,reverse=0;
        for(int n=0;n<rate*9;n+=128){
            dsp.Read(block,0,block.Length);
            step=Math.Max(step,Math.Abs(dsp.ClarityGain-previous));
            reverse+=Math.Max(0,previous-dsp.ClarityGain);
            previous=dsp.ClarityGain;
            if(n<rate*.4 && previous>.12)throw new Exception("early clarity return "+previous);
        }
        Check(previous>2.4 && step<.02 && reverse<.1,
            "smooth highs clarity restored "+rate+" gain "+previous.ToString("F2")+" max step "+step.ToString("F4"));
    }
    static void MovieAudio(int rate){
        foreach(bool live in new[]{false,true}){
            var c=new Controls {Volume=100,Tone=new Tone {RhythmEnabled=true,Trim=-18,Cut=150,Balance=100,VocalReduction=100}};
            const int frames=413;
            var raw=new ToneSource(rate,frames,.94,70,.03){invertBass=true};
            var dsp=new Dsp(new ToneSource(rate,frames,.94,70,.03){invertBass=true},c,live,true);
            var reference=new float[512];var received=new float[512];
            int total=0;
            foreach(int volume in new[]{100,50,0}){
                c.Volume=volume;
                int n=raw.Read(reference,0,400);
                if(dsp.Read(received,4,400)!=n)throw new Exception("movie read length");
                for(int i=0;i<n;i++)
                    if(Math.Abs(received[4+i]-reference[i]*volume*volume/10000.0)>1e-6)
                        throw new Exception("movie modified signal or inserted delay");
                total+=n;
            }
            Check(total==frames*2 && dsp.Read(received,0,128)==0 && !dsp.LiveDelay && dsp.Reduction==0 && dsp.EqGain(4)==0,
                "movie original samples and volume without lookahead "+rate+(live?" manual":" file"));
        }
    }
    static int RunChecks(string[] args) {
        if(args.Length==2 && args[0]=="--benchmark-eq"){
            if(args[1]=="off")return BenchmarkRhythm(true,0,0);
            if(args[1]=="on")return BenchmarkRhythm(true);
            if(args[1]=="vocal")return BenchmarkRhythm(true,60);
            throw new ArgumentException("off | on | vocal");
        }
        if(args.Length==2 && args[0]=="--benchmark-rhythm" && (args[1]=="on" || args[1]=="off"))
            return BenchmarkRhythm(args[1]=="on");
        Routing();
        FileCheck(Playback.SampleName);
        var serializer=new System.Xml.Serialization.XmlSerializer(typeof(Tone));
        var old=(Tone)serializer.Deserialize(new StringReader("<Tone><Bass>2</Bass></Tone>"));
        old.Validate();old.SelectMode(2);old.Bass=9;old.PunchHz=93;old.SelectMode(1);
        Check(old.ClarityEnabled && old.Bass==2 && old.BassCenter(0)==55 && old.VocalReduction==0,"legacy defaults");
        old.VocalReduction=60;
        var xml=new StringWriter();serializer.Serialize(xml,old);
        var restored=(Tone)serializer.Deserialize(new StringReader(xml.ToString()));
        restored.SelectMode(2);
        Check(restored.Bass==9 && restored.BassCenter(0)==93 && restored.VocalReduction==60,"mixer XML round trip");
        foreach(int rate in new[]{44100,48000}){
            SmoothHighs(rate,false);SmoothHighs(rate,true);ClarityAfterTreble(rate);
            MovieAudio(rate);
            EqAndVocals(rate);
            RhythmChecks(rate);
            UserEq(rate);
            var c=new Controls {Volume=100};
            c.Tone.Trim=0;
            double loud=Run(rate,c,.5,1000,rate*6),soft=Run(rate,c,.06,1000,rate*6);
            Check(loud/soft<4 && soft>.025,"leveling "+rate);
            Check(Run(rate,c,4,1000,rate+57)>.2,"linked limiting and draining "+rate);
            c.Compare=true;
            foreach(int hz in new[]{20,40,80,150}){
                c.Tone.Cut=hz;
                Check(Math.Abs(Run(rate,c,.2,hz,rate*2)-.1)<.001,"low cut in comparison "+hz);
            }
            c.Tone.CutEnabled=false;
            Check(Run(rate,c,.2,1000,67)>.1,"short file");
            Check(Run(rate,c,.2,20,rate*2)>.14,"cut off");
            Check(Run(rate,c,0,0,rate)==0,"silence");
        }
        foreach(string path in args){
            FileCheck(path);
            if(Path.GetExtension(path)==".mp4")VideoCheck(path);
        }
        Console.WriteLine(passed+" checks passed");
        return 0;
    }
}
