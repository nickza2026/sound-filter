using System;
using NAudio.Wave;

namespace SoundFilter {
    // The FIFO is upstream of all playback controls. Files can read ahead immediately.
    // Capture must wait for real samples; never over-read the live provider for priming.
    sealed class Rhythm {
        const int Stride=16;
        readonly int size, slots, points, window;
        readonly bool live;
        readonly double blockSeconds, analysisRate;
        readonly float[] fifo;
        readonly int[] lengths;
        readonly double[] power, full, signal;
        readonly Filter[] low={new Filter(),new Filter()};
        readonly Filter[] band=new Filter[4];
        int head, count, countdown;
        volatile bool started;
        bool ended, tracking;
        double history;
        public double Hit {get; private set;}
        public double Note {get; private set;}
        public double Pitch {get; private set;}
        public bool Delayed {get{return live && started;}}
        public int DelayFrames {get{return live?(slots-1)*size/2:0;}}

        public Rhythm(int rate,int frames,bool live){
            this.live=live;
            size=frames*2;
            points=frames/Stride;
            blockSeconds=frames/(double)rate;
            analysisRate=rate/(double)Stride;
            slots=1+(int)Math.Round(.4/blockSeconds);
            window=(int)Math.Round(.06/blockSeconds);
            fifo=new float[slots*size];lengths=new int[slots];
            power=new double[slots];full=new double[slots];
            signal=new double[slots*points*2];
            for(int ch=0;ch<2;ch++){
                low[ch].LowPass(rate,380);
                band[ch]=new Filter(analysisRate,85,.85);
                band[ch+2]=new Filter(analysisRate,85,.85);
            }
        }

        void Measure(int slot){
            double energy=0,total=0;
            for(int ch=0;ch<2;ch++){
                int src=slot*size+ch;
                for(int j=0;j<points;j++){
                    double sum=0;
                    for(int k=0;k<Stride;k++,src+=2){
                        double x=fifo[src];
                        if(double.IsNaN(x)||double.IsInfinity(x))x=0;
                        sum+=low[ch].Tick(x);
                        total+=x*x;
                    }
                    double decimated=sum/Stride;
                    signal[(slot*points+j)*2+ch]=decimated;
                    double y=band[ch+2].Tick(band[ch].Tick(decimated));
                    energy+=y*y;
                }
            }
            power[slot]=energy/(2*points);full[slot]=total/size;
        }
        double Mean(double[] levels,int start,int length){
            double sum=0;
            for(int i=start;i<start+length;i++)sum+=levels[(head+i)%slots];
            return sum/length;
        }

        // Goertzel power in a short, decimated stereo window. Sum powers, not L+R:
        // a bass note with opposing stereo phases still has energy.
        double Bin(double hz,int samples){
            double a=2*Math.Cos(2*Math.PI*hz/analysisRate),l1=0,l2=0,r1=0,r2=0;
            int j=head*points*2;
            for(int n=0;n<samples;n++){
                double l=signal[j++]+a*l1-l2,r=signal[j++]+a*r1-r2;
                l2=l1;l1=l;r2=r1;r1=r;
                if(j==signal.Length)j=0;
            }
            return (l1*l1+l2*l2-a*l1*l2+r1*r1+r2*r2-a*r1*r2)/(samples*samples);
        }
        void Classify(){
            // A short final window cannot distinguish a drum decay from end of file.
            // Let both scores decay rather than treating missing samples as silence.
            if(count<6*window){
                Note*=.9;
                return;
            }
            // Look past the attack. A kick decays quickly even over a sustained note.
            double onset=Mean(power,0,window);
            double body=Mean(power,2*window,window);
            double tail=Mean(power,4*window,Math.Min(2*window,slots-4*window));
            double later=Math.Min(body,tail);
            double weight=Dsp.Clamp((onset-1e-7)/.000008,0,1)
                *Dsp.Clamp((onset/(Mean(full,0,window)+1e-10)-.002)*50,0,1);
            double rise=Dsp.Clamp((onset-history)/(onset+1e-10)*1.5,0,1);
            double decay=Dsp.Clamp((onset-later)/(onset+1e-10)*1.6-.35,0,1);
            double transient=weight*rise*decay;
            Hit=Math.Max(Hit,transient);
            double sustain=weight*Dsp.Clamp((later/(onset+1e-10)-.22)*1.5,0,1);
            Note=0;
            if(sustain<.08)return;
            int samples=3*window*points;
            double best=0;
            for(int hz=40;hz<=155;hz+=5){
                double energy=Bin(hz,samples);
                if(energy>best){best=energy;Pitch=hz;}
            }
            if(best<1e-8)return;
            double harmonic=Bin(2*Pitch,samples);
            double tonal=Dsp.Clamp(best/(Mean(power,0,3*window)+1e-10),0,1);
            Note=sustain*tonal*(.75+.25*Dsp.Clamp(harmonic/(.06*best),0,1));
        }
        static int Pull(ISampleProvider source,float[] data,int offset,int size){
            int n=0;
            while(n<size){
                int got=source.Read(data,offset+n,size-n);
                if(got==0)break;
                n+=got;
            }
            if(n<size)Array.Clear(data,offset+n,size-n);
            return n;
        }
        public int ReadBlock(ISampleProvider source,float[] data,bool enabled){
            if(!started && !enabled)return Pull(source,data,0,size);
            started=true;
            if(!enabled){
                Hit=Note=history=0;tracking=false;
            }else if(!tracking){
                for(int i=0;i<count;i++)Measure((head+i)%slots);
                countdown=0;tracking=true;
            }
            while(count<slots && !ended){
                int slot=(head+count)%slots;
                int length=Pull(source,fifo,slot*size,size);
                if(length<size)ended=true;
                if(length==0)break;
                lengths[slot]=length;
                if(tracking)Measure(slot);
                count++;
                if(live)break;
            }
            if(count==0)return 0;
            if(live && !ended && count<slots){
                Array.Clear(data,0,size);return size;
            }
            if(tracking){
                Hit*=Math.Exp(-blockSeconds/.105);
                if(countdown--<=0){
                    Classify();
                    countdown=(int)Math.Round(.014/blockSeconds)-1;
                }
                history+=(power[head]-history)*(1-Math.Exp(-blockSeconds/.08));
            }
            int n=lengths[head];
            Array.Copy(fifo,head*size,data,0,size);
            power[head]=full[head]=0;
            head=(head+1)%slots;count--;
            return n;
        }
    }
}
