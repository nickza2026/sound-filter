using System;

namespace SoundFilter {
    // Parallel constant-peak filters. Measure the dry stereo power, then apply a
    // shared gain to each band. All audio buffers are allocated at startup.
    sealed class AutoEq {
        public static readonly double[] Hz={20,25,31.5,40,50,63,80,100,125,160,200,250,315,400,500,630,
            800,1000,1250,1600,2000,2500,3150,4000,5000,6300,8000,10000,12500,16000,20000};
        const int Count=31,Window=16;
        const double MaxCut=1.6;
        // Each group compares mean power per third octave against 500–1600 Hz.
        // The short window qualifies sustained brightness. The longer average sets
        // its depth, so a lone cymbal cannot leave a cut behind on the next phrase.
        sealed class Brightness {
            double above,hold;
            public double Cut {get;private set;}
            public void Reset(){above=hold=Cut=0;}
            public void Update(double seconds,double recent,double reference,double average,double mid){
                // Ignore quiet tails and use different entry and release thresholds.
                bool present=recent>3.16e-6;
                bool hot=present && recent>1.78*reference; // +2.5 dB
                above=hot?Math.Min(.22,above+seconds):0;
                double next=Cut;
                if(above>=.22){
                    hold=.55;
                    double excess=10*Math.Log10(Math.Max(1e-12,average)/Math.Max(1e-10,mid));
                    double x=Dsp.Clamp((excess-1)/8,0,1);
                    double level=Dsp.Clamp((10*Math.Log10(Math.Max(1e-12,average))+55)/12,0,1);
                    next=MaxCut*x*x*(3-2*x)*level;
                }else{
                    // Between +0.5 and +2.5 dB hold longer, but never latch indefinitely.
                    hold=Math.Max(0,hold-seconds*(present && recent>=1.12*reference?.5:1));
                    if(hold==0)next=0;
                }
                // Slew limit in dB, then interpolate both channels per sample in Process.
                double delta=(next-Cut)*(1-Math.Exp(-seconds/(next>Cut?.45:2.2)));
                Cut+=Dsp.Clamp(delta,-.65*seconds,1.8*seconds);
                if(next==0 && Cut<.002)Cut=0;
            }
        }
        readonly Brightness upper=new Brightness(),treble=new Brightness();
        readonly double[] recent=new double[Count];
        readonly double interval;
        double windowPower,quiet;
        // Depth before the user's Auto EQ strength and per-sample gain ramp.
        internal double UpperCut {get{return upper.Cut;}}
        internal double TrebleCut {get{return treble.Cut;}}
        readonly Filter[] left=new Filter[Count],right=new Filter[Count];
        readonly double[] power=new double[Count],level=new double[Count],mix=new double[Count],target=new double[Count];
        readonly double[] output;
        readonly double average,ramp,release,highAttack,highRecovery;
        readonly int bands;
        int windowBlocks;
        bool running;
        public AutoEq(double rate,int frames) {
            output=new double[frames*2];
            interval=Window*frames/rate;
            average=1-Math.Exp(-frames/(rate*.55));
            ramp=1-Math.Exp(-frames/(rate*.24));
            release=1-Math.Exp(-frames/(rate*.018));
            highAttack=1-Math.Exp(-frames/(rate*.38));
            highRecovery=1-Math.Exp(-frames/(rate*.85));
            for(int i=0;i<Count && Hz[i]<rate*.5;i++){
                // Approximate third-octave bandwidth after bilinear warping.
                double w=2*Math.PI*Hz[i]/rate;
                double q=4.32*Math.Sin(w)/w;
                left[i]=new Filter(rate,Hz[i],q);
                right[i]=new Filter(rate,Hz[i],q);
                bands++;
            }
        }
        public double GainDb(int i) {return 20*Math.Log10(1+System.Threading.Volatile.Read(ref mix[i]));}
        static double Mean(double[] energy,int first,int last){
            double sum=0;
            for(int k=first;k<=last;k++)sum+=energy[k];
            return sum/(last-first+1);
        }
        double Softening(int band){
            // Taper the outer edges and crossfade at the boundary of the two groups.
            switch(band){
                case 20:return .6*upper.Cut;
                case 21:case 22:return upper.Cut;
                case 23:return .8*upper.Cut+.2*treble.Cut;
                case 24:return .2*upper.Cut+.8*treble.Cut;
                case 25:case 26:return treble.Cut;
                case 27:return .6*treble.Cut;
                default:return 0;
            }
        }
        void Analyze(Tone tone,double total) {
            quiet=total<1e-6?quiet+interval:0;
            if(quiet>.8){
                // Do not carry a bright song's envelope across a silent track boundary.
                upper.Reset();treble.Reset();
                Array.Clear(power,0,bands);Array.Clear(target,0,bands);
                return;
            }
            double reference=Mean(recent,14,19),mid=Mean(power,14,19);
            upper.Update(interval,Mean(recent,20,23),reference,Mean(power,20,23),mid);
            treble.Update(interval,Mean(recent,24,27),reference,Mean(power,24,27),mid);
            for(int i=0;i<bands;i++)level[i]=10*Math.Log10(Math.Max(1e-12,power[i]));
            for(int i=0;i<bands;i++){
                // Smooth local peaks and dips, preserving the track's broad spectral slope.
                double sum=0;
                int start=Math.Max(0,i-2),end=Math.Min(bands-1,i+2);
                for(int k=start;k<=end;k++)if(k!=i)sum+=level[k];
                double difference=sum/Math.Max(1,end-start)-level[i];
                // A narrow dip between two peaks can disappear in the wider average.
                // Require both immediate neighbors to be stronger before filling it.
                if(i>0 && i+1<bands && difference>=0)
                    difference=Math.Max(difference,Math.Min(level[i-1],level[i+1])-level[i]);
                double db=Math.Sign(difference)*Math.Max(0,Math.Abs(difference)-1.5)*.4;
                // Avoid boosting absent content, the subsonic range or the clarity bell.
                double weight=Dsp.Clamp((level[i]+65)/15,0,1);
                if(tone.CutEnabled && Hz[i]<=tone.Cut)weight=0;
                if(Hz[i]<160 && tone.BassMode==0){db=Math.Min(0,db);weight*=.35;}
                if(tone.ClarityEnabled && tone.ClarityMax>0 && Hz[i]>=tone.ClarityHz*.65 && Hz[i]<=tone.ClarityHz*1.5)
                    db=Math.Min(0,db);
                db=Dsp.Clamp(db,-3,2);
                double cut=Softening(i);
                // Use the stronger of two cuts instead of stacking them. Fade a
                // positive correction out gradually as the broad cut comes in.
                if(cut>0)db=db<=0?Math.Min(db,-cut):db*(1-cut/MaxCut)-cut;
                db*=weight*tone.Balance*.01;
                target[i]=total<1e-6?0:Math.Pow(10,db/20)-1;
            }
        }
        public void Process(float[] data,Tone tone,bool compare,double total) {
            bool enabled=tone.Balance>0 && !compare;
            if(!enabled && !running)return;
            running=enabled;
            for(int j=0;j<data.Length;j++)output[j]=data[j];
            for(int i=0;i<bands;i++){
                double gain=mix[i];
                // Smooth the local EQ in the same range too, especially on recovery.
                double speed=i>=20 && i<=27 && quiet==0?(target[i]<gain?highAttack:highRecovery):ramp;
                double next=gain+((enabled?target[i]:0)-gain)*(enabled?speed:release);
                if(Math.Abs(next)<1e-7)next=0;
                if(next!=0)running=true;
                double step=(next-gain)*2/data.Length,energy=0;
                Filter l=left[i],r=right[i];
                for(int j=0;j<data.Length;j+=2){
                    double a=l.Tick(data[j]),b=r.Tick(data[j+1]);
                    energy+=a*a+b*b;
                    output[j]+=gain*a;output[j+1]+=gain*b;
                    gain+=step;
                }
                power[i]+=(energy/data.Length-power[i])*average;
                recent[i]+=energy/(data.Length*Window);
                System.Threading.Volatile.Write(ref mix[i],next);
            }
            for(int j=0;j<data.Length;j++)data[j]=(float)output[j];
            windowPower+=total;
            if(++windowBlocks==Window){
                if(enabled)Analyze(tone,windowPower/Window);
                windowBlocks=0;windowPower=0;
                Array.Clear(recent,0,bands);
            }
            if(!running){
                Array.Clear(power,0,bands);Array.Clear(target,0,bands);
                Array.Clear(recent,0,bands);windowPower=0;
                upper.Reset();treble.Reset();
                for(int i=0;i<bands;i++){left[i].Reset();right[i].Reset();}
                windowBlocks=0;quiet=0;
            }
        }
    }

    // Attenuate the middle of the stereo image with broad bells. The L-R
    // component stays intact. This also attenuates centered instruments.
    sealed class VocalReducer {
        readonly Filter low=new Filter(),mid=new Filter(),high=new Filter();
        readonly double ramp;
        double wet;
        public VocalReducer(double rate) {
            low.Peak(rate,490,-9,1.05);
            mid.Peak(rate,1350,-14,.9);
            high.Peak(rate,3400,-10,1.05);
            ramp=1-Math.Exp(-1/(rate*.018));
        }
        public double Process(float[] data,int percent){
            double target=percent*.01,peak=0;
            for(int j=0;j<data.Length;j+=2){
                double l=data[j],r=data[j+1];
                if(target>0 || wet>0){
                    wet+=(target-wet)*ramp;
                    double center=(l+r)*.5;
                    double delta=wet*(high.Tick(mid.Tick(low.Tick(center)))-center);
                    l+=delta;r+=delta;
                    data[j]=(float)l;data[j+1]=(float)r;
                }
                peak=Math.Max(peak,Math.Max(Math.Abs(l),Math.Abs(r)));
            }
            if(target==0 && wet>0 && wet<1e-7){
                wet=0;low.Reset();mid.Reset();high.Reset();
            }
            return peak;
        }
    }
}
