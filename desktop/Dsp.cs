using System;
using NAudio.Wave;

namespace SoundFilter {
    // Preferences are edited on the UI thread. Audio reads immutable snapshots.
    public sealed class Tone {
        public int BassMode, Cut=40, Level=75, Balance=65, VocalReduction;
        public double Bass, AutoMax=9, Warmth, Trim=-3;
        public bool CutEnabled=true;
        public bool ClarityEnabled=true;
        public bool RhythmEnabled;
        public double ClarityMax=3;
        public int SoftHz, PunchHz, WarmthHz=175, ClarityHz=3200;
        // Unset gains inherit Bass from pre-mixer settings.
        public double? SoftGain, PunchGain;
        public void SelectMode(int mode) {
            if(!SoftGain.HasValue)SoftGain=Bass;
            if(!PunchGain.HasValue)PunchGain=Bass;
            if(BassMode==1)SoftGain=Bass;
            if(BassMode==2)PunchGain=Bass;
            if(mode==1)Bass=SoftGain??Bass;
            if(mode==2)Bass=PunchGain??Bass;
            BassMode=mode;
        }
        [System.Xml.Serialization.XmlIgnore] public bool Small;
        public double BassCenter(double impact,bool followCut=true) {
            double punch=BassMode==1?0:BassMode==2?1:impact;
            return CenterFor(punch,followCut);
        }
        public double CenterFor(double punch,bool followCut=true) {
            double center=Small?95+40*punch:55+30*punch;
            if(BassMode==1 && SoftHz!=0)center=SoftHz;
            if(BassMode==2 && PunchHz!=0)center=PunchHz;
            // Keep both voicings distinct even when the user raises Low Cut.
            return followCut && CutEnabled?Math.Max(center,Cut*(1.1+.25*punch)):center;
        }
        public Tone Copy() { return (Tone)MemberwiseClone(); }
        public static Tone Desk() { return new Tone { Small=true, Cut=80, Bass=-1, Warmth=.5, Trim=-6, Balance=45 }; }
        public void Validate() {
            BassMode=Math.Max(0,Math.Min(2,BassMode));
            Cut=Math.Max(20,Math.Min(150,Cut));
            Level=Math.Max(0,Math.Min(100,Level));
            Balance=Math.Max(0,Math.Min(100,Balance));
            VocalReduction=Math.Max(0,Math.Min(100,VocalReduction));
            AutoMax=Dsp.Clamp(AutoMax,0,12);
            if(SoftGain.HasValue)SoftGain=Dsp.Clamp(SoftGain.Value,-6,12);
            if(PunchGain.HasValue)PunchGain=Dsp.Clamp(PunchGain.Value,-6,12);
            if(SoftHz!=0)SoftHz=Math.Max(40,Math.Min(220,SoftHz));
            if(PunchHz!=0)PunchHz=Math.Max(40,Math.Min(220,PunchHz));
            WarmthHz=Math.Max(120,Math.Min(600,WarmthHz));
            ClarityHz=Math.Max(1500,Math.Min(5500,ClarityHz));
            ClarityMax=Dsp.Clamp(ClarityMax,0,5);
            Bass=Dsp.Clamp(Bass,-6,12); Warmth=Dsp.Clamp(Warmth,-3,2); Trim=Dsp.Clamp(Trim,-18,0);
        }
    }
    public sealed class Controls {
        public volatile Tone Tone = new Tone();
        public volatile bool Compare;
        public volatile int Volume=60;
    }
    // Biquads with independent state for each channel.
    sealed class Filter {
        double b0,b1,b2,a1,a2,z1,z2;
        public Filter() {}
        public void Reset() {z1=z2=0;}
        public Filter(double rate,double hz,double q) { BandPass(rate,hz,q); }
        public void BandPass(double rate,double hz,double q) {
            double w=2*Math.PI*hz/rate, k=Math.Sin(w)/(2*q);
            b0=k/(1+k); b2=-b0; a1=-2*Math.Cos(w)/(1+k); a2=(1-k)/(1+k);
        }
        public void Peak(double rate,double hz,double db,double q=.95) {
            double w=2*Math.PI*hz/rate, alpha=Math.Sin(w)/(2*q);
            double a=Math.Pow(10,db/40), norm=1/(1+alpha/a);
            b0=(1+alpha*a)*norm; b1=a1=-2*Math.Cos(w)*norm;
            b2=(1-alpha*a)*norm; a2=(1-alpha/a)*norm;
        }
        public void LowPass(double rate,double hz) {
            double k=Math.Tan(Math.PI*hz/rate);
            double norm=1/(1+Math.Sqrt(2)*k+k*k);
            b2=b0=k*k*norm;b1=2*b0;
            a1=2*(k*k-1)*norm;a2=(1-Math.Sqrt(2)*k+k*k)*norm;
        }
        public void HighPass(double rate,double hz) {
            double k=Math.Tan(Math.PI*hz/rate);
            b2=b0=1/(1+Math.Sqrt(2)*k+k*k); b1=-2*b0;
            a1=2*(k*k-1)*b0; a2=(1-Math.Sqrt(2)*k+k*k)*b0;
        }
        public double Tick(double x) {
            double y=x*b0+z1;
            z1=x*b1+z2-a1*y; z2=x*b2-a2*y;
            return y;
        }
    }
    public sealed class Dsp : ISampleProvider {
        const int Frames=128, Size=Frames*2;
        const double Ceiling=.7943282347242815; // -2 dBFS sample peak
        readonly ISampleProvider source;
        readonly Controls control;
        readonly Rhythm rhythm;
        readonly bool direct;
        public volatile float KickScore,NoteScore;
        public bool LiveDelay {get{return !direct && rhythm.Delayed;}}
        readonly double rate,dt,lp;
        readonly Filter[] cut=new Filter[2],impactBand=new Filter[2];
        readonly AutoEq eq;
        readonly VocalReducer vocals;
        public double EqGain(int index){return direct?0:eq.GainDb(index);}
        readonly Filter[] bass={new Filter(),new Filter()}, warmth={new Filter(),new Filter()};
        readonly Filter[] clarity={new Filter(),new Filter()},presence=new Filter[4],voice=new Filter[2];
        double clarityDb,clarityHz,warmthHz,voicePower,highPower;
        public volatile float ClarityGain;
        // Fixed analysis bands per profile, independent of the moving playback EQ.
        readonly Filter[] detector=new Filter[10];
        double bassDb,center,warmthDb,analysisHz,bassEnergy,midEnergy,autoDb;
        public volatile float BassGain;
        public volatile float BassHz;
        readonly double[] lows=new double[2], sums=new double[3], avg=new double[2];
        double leveling;
        readonly float[] block=new float[Size], previous=new float[Size], ready=new float[Size];
        int pos,available,previousCount;
        bool eof,first=true;
        double hz,wet,amplitude,quiet,fast,slow,impact,lastRequired=1,limit=1;
        public volatile float PeakIn,PeakOut,Reduction;
        public double LevelGain {get{return System.Threading.Volatile.Read(ref leveling);}}
        public WaveFormat WaveFormat { get; private set; }
        public Dsp(ISampleProvider input,Controls controls,bool live=false,bool direct=false) {
            if(input.WaveFormat.Channels!=2) throw new ArgumentException("ต้องใช้สัญญาณสเตอริโอ");
            source=input; control=controls; WaveFormat=input.WaveFormat; rate=WaveFormat.SampleRate;
            this.direct=direct;
            if(direct)return;
            rhythm=new Rhythm(WaveFormat.SampleRate,Frames,live);
            eq=new AutoEq(rate,Frames);vocals=new VocalReducer(rate);
            dt=Frames/rate; lp=1-Math.Exp(-2*Math.PI*145/rate);
            for(int ch=0;ch<2;ch++){
                int p=ch*5;
                voice[ch]=new Filter(rate,900,1.2);
                // Cascaded detectors keep a loud 1 kHz voice from counting as treble.
                presence[ch]=new Filter(rate,3400,1.6);
                presence[ch+2]=new Filter(rate,3400,1.6);
                for(int k=0;k<3;k++)detector[p+k]=new Filter();
                detector[p+3]=new Filter(rate,900,.55);
                detector[p+4]=new Filter(rate,900,.55);
                cut[ch]=new Filter();
                impactBand[ch]=new Filter(rate,85,1.25);
            }
        }
        public static double Clamp(double v,double lo,double hi) {
            return double.IsNaN(v)?lo:Math.Min(hi,Math.Max(lo,v));
        }
        static double Db(double energy) { return 10*Math.Log10(Math.Max(1e-12,energy)); }
        static double Gain(double db) { return Math.Pow(10,db/20); }
        double Ease(double value,double target,double time) { return value+(target-value)*(1-Math.Exp(-dt/time)); }

        void UpdateBass(double low,double mid,bool silent,bool reset) {
            if(reset) {
                bassEnergy=midEnergy=autoDb=0;
                return;
            }
            // Average stereo power, not summed samples. React sooner to a loud bass entrance.
            bassEnergy=Ease(bassEnergy,low,low>bassEnergy?.36:1.2);
            midEnergy=Ease(midEnergy,mid,.85);
            double relative=Db(bassEnergy)-Db(midEnergy);
            double target=Clamp(3-.6*relative,-4,12);
            if(silent || bassEnergy+midEnergy<.000004)target=0;
            else if(target>0)target*=Clamp((relative+29)/9,0,1);
            autoDb=Ease(autoDb,target,target<autoDb?.18:1.25);
        }
        // Use pre-EQ energy so the boost cannot feed its own detector.
        void UpdateClarity(Tone tone,double vocal,double high,bool compare) {
            voicePower=Ease(voicePower,vocal/Size,.65);
            highPower=Ease(highPower,high/Size,.65);
            double deficit=Db(voicePower)-Db(highPower);
            double strength=Clamp((deficit-4)/10,0,1)*Clamp((Db(voicePower)+55)/12,0,1);
            strength*=Clamp((24-deficit)/6,0,1);
            // Avoid adding presence back while Auto EQ is softening a bright passage.
            if(tone.Balance>0 && !compare)
                strength*=1-Clamp(Math.Max(eq.UpperCut,eq.TrebleCut)*tone.Balance/60,0,1);
            if(highPower<1e-9 || quiet>.12)strength=0;
            bool enabled=tone.ClarityEnabled && !compare && tone.ClarityMax>0;
            double target=enabled?strength*tone.ClarityMax:0;
            clarityDb=Ease(clarityDb,target,!enabled?.016:target<clarityDb?.12:.65);
            ClarityGain=(float)clarityDb;
        }
        void Update(Tone t,double low,double mid) {
            for(int i=0;i<3;i++) sums[i]/=Size;
            bool silence=sums[0]<1e-6;
            quiet=silence?quiet+dt:0;
            bool reset=quiet>.8;
            UpdateBass(low/Size,mid/Size,silence,reset);
            for(int i=0;i<2;i++) avg[i]=reset?0:Ease(avg[i],sums[i],.55);
            fast=Ease(fast,sums[2],.035); slow=Ease(slow,sums[2],.55);
            impact=Math.Max(impact*Math.Exp(-dt/.6),Clamp((fast/(slow+.00001)-1.7)/2.8,0,1));
            bool active=!silence && avg[0]>.000032;
            double reference=Db(avg[0]);
            double target=Clamp((-18-reference)*.85,-10,avg[0]>.08*avg[1]?6:0)*t.Level/100;
            if(!active) target=leveling;
            if(reset || t.Level==0) target=0;
            leveling=Ease(leveling,target,t.Level==0?.06:reset?.15:target<leveling?.28:1.65);
        }
        // Look one block ahead, ramp both channels together and drain the final partial block.
        bool Fill() {
            if(eof && previousCount==0) return false;
            Tone t=control.Tone;
            bool compare=control.Compare;
            bool automatic=t.BassMode==0;
            bool follow=automatic && t.RhythmEnabled && t.AutoMax>0 && !compare;
            int n=eof?0:rhythm.ReadBlock(source,block,follow);
            if(n<Size)eof=true;
            if((n&1)!=0) throw new InvalidOperationException("ข้อมูลสเตอริโอไม่ครบเฟรม");
            Array.Clear(block,n,Size-n); Array.Clear(sums,0,sums.Length);
            double volume=control.Volume*.01;
            double next=Gain(t.Trim+(compare?0:leveling))*volume*volume;
            if(first) { center=t.BassCenter(impact); hz=t.Cut; wet=t.CutEnabled?1:0; amplitude=next; first=false; }
            // User EQ follows the automatic detector, even at low input levels.
            double hit=rhythm.Hit,note=rhythm.Note*(1-hit);
            KickScore=(float)hit;NoteScore=(float)note;
            double focus=impact;
            if(follow){
                // Keep uncertain passages on the original automatic curve.
                double pitch=Clamp((rhythm.Pitch-(t.Small?95:55))/(t.Small?40:30),0,1);
                focus+=hit*(1-focus)+note*(pitch-impact);
            }
            center=Ease(center,t.BassCenter(focus),follow && hit>.2?.014:.075);
            BassHz=(float)center;
            // Very high Low Cut settings move the bell into the lower vocal range.
            double maxBoost=Math.Min(t.AutoMax,Math.Max(2,12-(center-125)*.16));
            // Shape the existing bell instead of stacking boosts. Ease back on loud notes.
            double adjustment=hit*2.2*Clamp(1+autoDb/4,0,1)+note*Clamp(autoDb*.45,-1.5,1.5);
            double requested=automatic?(t.AutoMax==0?0:Clamp(autoDb+adjustment,-4,maxBoost)):t.Bass;
            bassDb=Ease(bassDb,compare?0:requested,follow && hit>.2?.012:.08);
            BassGain=(float)bassDb;
            double sensorHz=t.CenterFor(.5);
            if(sensorHz!=analysisHz){
                analysisHz=sensorHz;
                for(int ch=0;ch<2;ch++)for(int k=0;k<3;k++)
                    detector[ch*5+k].BandPass(rate,sensorHz,.75);
            }
            warmthDb=Ease(warmthDb,compare?0:t.Warmth,.08);
            hz=Ease(hz,t.Cut,.04);
            double delta=(Ease(amplitude,next,next>amplitude?.22:.014)-amplitude)/Frames;
            double dw=(Ease(wet,t.CutEnabled?1:0,.018)-wet)/Frames;
            double inputPeak=0,low=0,mid=0,vocal=0,high=0;
            warmthHz=warmthHz==0?t.WarmthHz:Ease(warmthHz,t.WarmthHz,.04);
            clarityHz=clarityHz==0?t.ClarityHz:Ease(clarityHz,t.ClarityHz,.04);
            for(int ch=0;ch<2;ch++) {
                int p=ch*5;
                cut[ch].HighPass(rate,hz);
                bass[ch].Peak(rate,center,bassDb,automatic?1.25:.95);
                warmth[ch].Peak(rate,warmthHz,warmthDb);
                clarity[ch].Peak(rate,clarityHz,clarityDb,.9);
                for(int i=0;i<Frames;i++) {
                    int j=i*2+ch;
                    double raw=block[j];
                    if(double.IsNaN(raw)||double.IsInfinity(raw)) raw=0;
                    double x=raw+(cut[ch].Tick(raw)-raw)*(wet+i*dw);
                    double v=voice[ch].Tick(x),h=presence[ch+2].Tick(presence[ch].Tick(x));
                    vocal+=v*v;high+=h*h;
                    double b=detector[p+2].Tick(detector[p+1].Tick(detector[p].Tick(x)));
                    double m=detector[p+4].Tick(detector[p+3].Tick(x));
                    low+=b*b;mid+=m*m;
                    lows[ch]+=(x-lows[ch])*lp;
                    double weighted=x-.65*lows[ch];
                    sums[0]+=weighted*weighted; sums[1]+=raw*raw;
                    double beat=impactBand[ch].Tick(x);
                    sums[2]+=beat*beat;
                    block[j]=(float)x;
                    inputPeak=Math.Max(inputPeak,Math.Abs(raw));
                }
            }
            eq.Process(block,t,compare,sums[0]/Size);
            for(int ch=0;ch<2;ch++)for(int j=ch;j<Size;j+=2){
                double y=clarity[ch].Tick(warmth[ch].Tick(bass[ch].Tick(block[j])));
                block[j]=(float)(y*(amplitude+delta*(j/2)));
            }
            double peak=vocals.Process(block,compare?0:t.VocalReduction);
            amplitude+=delta*Frames; wet+=dw*Frames;
            Update(t,low,mid);
            UpdateClarity(t,vocal,high,compare);
            double required=peak>Ceiling?Ceiling/peak:1;
            double end=Math.Min(Math.Min(required,lastRequired),Ease(limit,1,.15)),outPeak=0;
            pos=0; available=previousCount;
            for(int j=0;j<available;j++) {
                ready[j]=(float)(previous[j]*(limit+(end-limit)*(j/2)/Frames));
                outPeak=Math.Max(outPeak,Math.Abs(ready[j]));
            }
            Array.Copy(block,previous,n);
            previousCount=n; limit=end; lastRequired=required;
            float decay=(float)Math.Exp(-dt/.28);
            PeakIn=Math.Max(PeakIn*decay,(float)inputPeak);
            PeakOut=Math.Max(PeakOut*decay,(float)outPeak);
            Reduction=Math.Max(Reduction*decay,(float)(-20*Math.Log10(end)));
            return available>0 || n>0;
        }
        public int Read(float[] buffer,int offset,int count) {
            // For files and manually patched inputs only. No analysis, lookahead
            // or limiter. Browser movie mode disconnects the audio graph entirely.
            if(direct){
                int n=source.Read(buffer,offset,count);
                float volume=control.Volume*.01f,peak=0;
                for(int i=offset;i<offset+n;i++){
                    float sample=buffer[i];
                    if(float.IsNaN(sample) || float.IsInfinity(sample))sample=0;
                    peak=Math.Max(peak,Math.Abs(sample));
                    buffer[i]=sample*volume*volume;
                }
                PeakIn=peak;PeakOut=peak*volume*volume;
                return n;
            }
            int written=0;
            while(written<count) {
                if(pos==available && !Fill()) break;
                int n=Math.Min(available-pos,count-written);
                Array.Copy(ready,pos,buffer,offset+written,n);
                pos+=n; written+=n;
            }
            return written;
        }
    }
}
