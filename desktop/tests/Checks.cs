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
class Checks {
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
    static void UserEq(int rate){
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
    static int RunChecks(string[] args) {
        Routing();
        foreach(int rate in new[]{44100,48000}){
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
