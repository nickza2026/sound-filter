using System;
using NAudio.Wave;

namespace SoundFilter {
    // Preferences are edited on the UI thread. Audio reads immutable snapshots.
    public sealed class Tone {
        public int BassMode, Cut=40, Level=75, Balance=65;
        public double Bass, AutoMax=9, Warmth, Trim=-3;
        public bool CutEnabled=true;
        [System.Xml.Serialization.XmlIgnore] public bool Small;
        public double BassCenter(double impact,bool followCut=true) {
            double punch=BassMode==1?0:BassMode==2?1:impact;
            return CenterFor(punch,followCut);
        }
        public double CenterFor(double punch,bool followCut=true) {
            double center=Small?95+40*punch:55+30*punch;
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
            AutoMax=Dsp.Clamp(AutoMax,0,12);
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
        readonly double rate,dt,lp;
        readonly Filter[] filters = new Filter[10];
        readonly Filter[] bass={new Filter(),new Filter()}, warmth={new Filter(),new Filter()};
        // Fixed analysis bands per profile, independent of the moving playback EQ.
        readonly Filter[] detector=new Filter[10];
        double bassDb,center,warmthDb,analysisHz,bassEnergy,midEnergy,autoDb;
        public volatile float BassGain;
        public volatile float BassHz;
        readonly double[] lows=new double[2], sums=new double[6], avg=new double[6];
        readonly double[] mix=new double[4], step=new double[4], change=new double[5];
        readonly float[] block=new float[Size], previous=new float[Size], ready=new float[Size];
        int pos,available,previousCount;
        bool eof,first=true;
        double hz,wet,amplitude,quiet,fast,slow,impact,lastRequired=1,limit=1;
        public volatile float PeakIn,PeakOut,Reduction;
        public double Adjustment(int i) { return System.Threading.Volatile.Read(ref change[i]); }
        public WaveFormat WaveFormat { get; private set; }
        public Dsp(ISampleProvider input,Controls controls) {
            if(input.WaveFormat.Channels!=2) throw new ArgumentException("ต้องใช้สัญญาณสเตอริโอ");
            source=input; control=controls; WaveFormat=input.WaveFormat; rate=WaveFormat.SampleRate;
            dt=Frames/rate; lp=1-Math.Exp(-2*Math.PI*145/rate);
            for(int ch=0;ch<2;ch++){
                int p=ch*5;
                for(int k=0;k<3;k++)detector[p+k]=new Filter();
                detector[p+3]=new Filter(rate,900,.55);
                detector[p+4]=new Filter(rate,900,.55);
                filters[p]=new Filter();
                filters[p+1]=new Filter(rate,55,1.15);
                filters[p+2]=new Filter(rate,85,1.25);
                filters[p+3]=new Filter(rate,175,1.35);
                filters[p+4]=new Filter(rate,Math.Min(4300,rate*.42),.85);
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
        void Update(Tone t,double low,double mid) {
            for(int i=0;i<6;i++) sums[i]/=Size;
            bool silence=sums[0]<1e-6;
            quiet=silence?quiet+dt:0;
            bool reset=quiet>.8;
            UpdateBass(low/Size,mid/Size,silence,reset);
            for(int i=0;i<6;i++) avg[i]=reset?0:Ease(avg[i],sums[i],.55);
            fast=Ease(fast,sums[3],.035); slow=Ease(slow,sums[3],.55);
            impact=Math.Max(impact*Math.Exp(-dt/.6),Clamp((fast/(slow+.00001)-1.7)/2.8,0,1));
            double punch=t.BassMode==1?0:t.BassMode==2?1:impact;
            bool active=!silence && avg[0]>.000032;
            double reference=Db(avg[0]);
            double target=Clamp((-18-reference)*.85,-10,avg[0]>.08*avg[1]?6:0)*t.Level/100;
            if(!active) target=change[0];
            if(reset || t.Level==0) target=0;
            change[0]=Ease(change[0],target,t.Level==0?.06:reset?.15:target<change[0]?.28:1.65);
            for(int i=1;i<=4;i++) {
                double relative=Db(avg[i+1])-reference;
                double ideal=i==1?-5-3*punch:i==2?-6+3*punch:i==3?-5:-8;
                double presence=Clamp((relative+24)/10,0,1);
                double dest=Clamp((ideal-relative)*.62,-5,i<=2?2.5*presence:0)*t.Balance/100;
                if(i<=2 && t.CutEnabled && t.Cut>(i==1?55:85)) dest=Math.Min(dest,0);
                if(!active) dest=reset?0:change[i];
                // Auto bass owns the two low bands. Do not boost or cut them twice.
                bool disabled=t.Balance==0 || (i<=2 && t.BassMode==0);
                if(disabled)dest=0;
                change[i]=Ease(change[i],dest,disabled?.06:reset?.15:dest<change[i]?.16:.85);
            }
        }
        // Look one block ahead, ramp both channels together and drain the final partial block.
        bool Fill() {
            if(eof && previousCount==0) return false;
            int n=0;
            while(!eof && n<Size) {
                int got=source.Read(block,n,Size-n);
                if(got==0) { eof=true; break; }
                n+=got;
            }
            if((n&1)!=0) throw new InvalidOperationException("ข้อมูลสเตอริโอไม่ครบเฟรม");
            Array.Clear(block,n,Size-n); Array.Clear(sums,0,6);
            Tone t=control.Tone;
            bool compare=control.Compare;
            double volume=control.Volume*.01;
            double next=Gain(t.Trim+(compare?0:change[0]))*volume*volume;
            if(first) { center=t.BassCenter(impact); hz=t.Cut; wet=t.CutEnabled?1:0; amplitude=next; first=false; }
            // User EQ follows the automatic detector, even at low input levels.
            center=Ease(center,t.BassCenter(impact),.075);
            BassHz=(float)center;
            bool automatic=t.BassMode==0;
            // Very high Low Cut settings move the bell into the lower vocal range.
            double maxBoost=Math.Min(t.AutoMax,Math.Max(2,12-(center-125)*.16));
            double requested=automatic?(t.AutoMax==0?0:Math.Min(maxBoost,autoDb)):t.Bass;
            bassDb=Ease(bassDb,compare?0:requested,.08);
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
            for(int k=0;k<4;k++) step[k]=(Ease(mix[k],compare?0:Gain(change[k+1])-1,.018)-mix[k])/Frames;
            double inputPeak=0,peak=0,low=0,mid=0;
            for(int ch=0;ch<2;ch++) {
                int p=ch*5;
                filters[p].HighPass(rate,hz);
                bass[ch].Peak(rate,center,bassDb,automatic?1.25:.95);
                warmth[ch].Peak(rate,175,warmthDb);
                for(int i=0;i<Frames;i++) {
                    int j=i*2+ch;
                    double raw=block[j];
                    if(double.IsNaN(raw)||double.IsInfinity(raw)) raw=0;
                    double x=raw+(filters[p].Tick(raw)-raw)*(wet+i*dw);
                    double b=detector[p+2].Tick(detector[p+1].Tick(detector[p].Tick(x)));
                    double m=detector[p+4].Tick(detector[p+3].Tick(x));
                    low+=b*b;mid+=m*m;
                    lows[ch]+=(x-lows[ch])*lp;
                    double weighted=x-.65*lows[ch];
                    sums[0]+=weighted*weighted; sums[1]+=raw*raw;
                    double y=x;
                    for(int k=0;k<4;k++) {
                        double band=filters[p+k+1].Tick(x);
                        sums[k+2]+=band*band;
                        y+=band*(mix[k]+step[k]*i);
                    }
                    y=warmth[ch].Tick(bass[ch].Tick(y))*(amplitude+delta*i);
                    block[j]=(float)y;
                    inputPeak=Math.Max(inputPeak,Math.Abs(raw)); peak=Math.Max(peak,Math.Abs(y));
                }
            }
            amplitude+=delta*Frames; wet+=dw*Frames;
            for(int k=0;k<4;k++) mix[k]+=Frames*step[k];
            Update(t,low,mid);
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
