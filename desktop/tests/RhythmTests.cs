using System;
using System.Diagnostics;
using NAudio.Wave;
using SoundFilter;

partial class Checks {
    // Precomputed input, including a stereo phase reversal. No decoding, trigonometry
    // or file access is charged to the DSP inside the timed loop.
    sealed class Loop : ISampleProvider {
        readonly float[] samples;
        int at,left;
        public WaveFormat WaveFormat { get; private set; }
        public Loop(int rate,int frames,bool beats,bool notes,double noteVolume=.06,double hitVolume=.11){
            WaveFormat=WaveFormat.CreateIeeeFloatWaveFormat(rate,2);
            samples=new float[2*rate];
            left=frames*2;
            for(int i=0;i<rate;i++){
                double t=i/(double)rate,u=t%.5,w=t*2*Math.PI;
                double bass=notes?noteVolume*(Math.Sin(w*75)+.25*Math.Sin(w*150)):0;
                if(beats && u<.09)bass+=hitVolume*Math.Sin(u*75*2*Math.PI)*Math.Exp(-u*28);
                double mid=.1*Math.Sin(w*1000);
                samples[2*i]=(float)(mid+bass);
                samples[2*i+1]=(float)(mid-bass);
            }
        }
        public int Read(float[] data,int offset,int count){
            int n=Math.Min(left,count),copied=0;
            while(copied<n){
                int len=Math.Min(samples.Length-at,n-copied);
                Array.Copy(samples,at,data,offset+copied,len);
                at=(at+len)%samples.Length;copied+=len;
            }
            left-=n;return n;
        }
    }

    static void RhythmChecks(int rate){
        int frames=rate*3+57;
        var samples=new float[256];
        foreach(bool desk in new[]{false,true})foreach(bool note in new[]{false,true}){
            var t=new Tone {Small=desk,RhythmEnabled=true,Level=0,Balance=0,AutoMax=6};
            var dsp=new Dsp(new Loop(rate,frames,!note,note),new Controls {Tone=t,Volume=100});
            double kick=0,held=0,peak=0,gain=0;
            int n,total=0;
            while((n=dsp.Read(samples,0,samples.Length))>0){
                total+=n/2;
                foreach(float x in samples)peak=Math.Max(peak,Math.Abs(x));
                if(total>rate && total<rate*2){
                    kick=Math.Max(kick,dsp.KickScore);
                    held=Math.Max(held,dsp.NoteScore);
                }
                gain=Math.Max(gain,dsp.BassGain);
            }
            string label=rate+(desk?" desk":" PA")+(note?" sustain":" hit");
            Check(total==frames && peak<=.794329 && gain<=6.001,"rhythm length, ceiling "+label);
            Check(note?held>.6 && kick<.2:kick>.65 && held<.2,
                label+" hit="+kick.ToString("F2")+" held="+held.ToString("F2"));
        }
        // Dropping the effect during a live stream must neither skip nor repeat audio.
        var source=new Loop(rate,frames,true,true);
        var dry=new Rhythm(rate,128,true);
        var expected=new Loop(rate,frames,true,true);
        int length=0,skipped=0,got;
        float[] reference=new float[256];
        while((got=dry.ReadBlock(source,samples,length<rate || length>rate*2))>0){
            if(skipped<dry.DelayFrames){
                for(int i=0;i<got;i++)if(samples[i]!=0)throw new Exception("priming");
                skipped+=got/2;continue;
            }
            if(got!=expected.Read(reference,0,256))throw new Exception("drain");
            for(int i=0;i<got;i++)if(samples[i]!=reference[i])throw new Exception("live discontinuity");
            length+=got/2;
        }
        Check(length==frames && Math.Abs(skipped-.4*rate)<65,"400 ms live FIFO and A/B continuity "+rate);
        // First live enable inserts a single priming interval, even if immediately
        // switched off. After that, the two paths must stay sample-aligned.
        dry=new Rhythm(rate,128,true);
        source=new Loop(rate,frames,true,true);
        expected=new Loop(rate,frames,true,true);
        int blocks=0;length=0;
        while((got=dry.ReadBlock(source,samples,blocks==20 || blocks>250))>0){
            bool priming=blocks>=20 && blocks<20+dry.DelayFrames/128;
            blocks++;
            if(priming){
                for(int i=0;i<got;i++)if(samples[i]!=0)throw new Exception("midplay priming");
                continue;
            }
            if(got!=expected.Read(reference,0,256))throw new Exception("midplay drain");
            for(int i=0;i<got;i++)if(samples[i]!=reference[i])throw new Exception("midplay ordering");
            length+=got/2;
        }
        Check(length==frames,"live enable then immediate off "+rate);
        var file=new Rhythm(rate,128,false);
        source=new Loop(rate,rate/4,false,true);
        length=0;
        while((got=file.ReadBlock(source,samples,true))>0){
            length+=got/2;
            if(file.Hit>.01)throw new Exception("false kick at EOF");
        }
        Check(length==rate/4,"short file, no false decay at EOF "+rate);
        // The stereo difference isolates our synthetic bass. Check the rendered
        // signal changes on a hit, not just the value on the meter.
        var plain=new Controls {Tone=new Tone {Level=0,Balance=0,CutEnabled=false}};
        var tuned=new Controls {Tone=plain.Tone.Copy()};
        tuned.Tone.RhythmEnabled=true;
        var a=new Dsp(new Loop(rate,frames,true,true,.065,.25),plain);
        var b=new Dsp(new Loop(rate,frames,true,true,.065,.25),tuned);
        double dryHit=0,wetHit=0;
        for(int i=0;i<rate*2;i+=128){
            a.Read(reference,0,256);b.Read(samples,0,256);
            if(i<rate || i% (rate/2)>rate*.06)continue;
            for(int j=0;j<256;j+=2){
                dryHit+=Math.Pow(reference[j]-reference[j+1],2);
                wetHit+=Math.Pow(samples[j]-samples[j+1],2);
            }
        }
        double delta=10*Math.Log10(wetHit/dryHit);
        Check(delta>.15,"rendered transient change "+rate+" "+delta.ToString("F2")+" dB");
        var c=new Controls{Volume=100,Tone=new Tone {Level=0,Balance=0,Trim=0,RhythmEnabled=true}};
        var mixed=new Dsp(new Loop(rate,rate*5,true,true,.04,.29),c);
        double maxHit=0,maxHeld=0;
        for(int i=0;i<rate*2;i+=128){
            mixed.Read(samples,0,samples.Length);
            maxHit=Math.Max(maxHit,mixed.KickScore);maxHeld=Math.Max(maxHeld,mixed.NoteScore);
        }
        Check(maxHit>.5 && maxHeld>.4,"hit over sustained note "+rate);
        c.Compare=true;
        mixed.Read(new float[rate*2],0,rate*2);
        Check(Math.Abs(mixed.BassGain)<.01 && mixed.KickScore==0 && mixed.NoteScore==0,"rhythm bypass "+rate);
        c.Compare=false;c.Tone.AutoMax=0;
        mixed.Read(new float[rate*2],0,rate*2);
        Check(Math.Abs(mixed.BassGain)<.01 && mixed.KickScore==0 && mixed.NoteScore==0,"rhythm zero ceiling "+rate);
        c.Tone.AutoMax=9;c.Tone.SelectMode(2);c.Tone.Bass=3;
        mixed.Read(new float[rate*2],0,rate*2);
        Check(Math.Abs(mixed.BassGain-3)<.01 && mixed.KickScore==0,"manual unaffected "+rate);
        Check(Run(rate,new Controls{Tone=new Tone{RhythmEnabled=true}},0,0,rate)==0,"rhythm silence "+rate);
    }

    static int BenchmarkRhythm(bool enabled,int vocal=0,int balance=65){
        const int rate=48000,seconds=180,frames=128,warmup=rate*8/frames;
        var controls=new Controls{Tone=new Tone{RhythmEnabled=enabled,Small=true,CutEnabled=false,VocalReduction=vocal,Balance=balance}};
        var dsp=new Dsp(new Loop(rate,rate*(seconds+10),true,true,.04,.27),controls,true);
        float[] data=new float[frames*2];
        var times=new long[rate*seconds/frames];
        for(int i=0;i<warmup;i++)dsp.Read(data,0,data.Length);
        using(var process=Process.GetCurrentProcess()){
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            int gc=GC.CollectionCount(0);
            TimeSpan cpu=process.TotalProcessorTime;
            var sw=Stopwatch.StartNew();
            for(int i=0;i<times.Length;i++){
                long tick=Stopwatch.GetTimestamp();
                if(dsp.Read(data,0,data.Length)!=data.Length)throw new Exception("short input");
                times[i]=Stopwatch.GetTimestamp()-tick;
            }
            sw.Stop();
            double used=(process.TotalProcessorTime-cpu).TotalSeconds;
            int collections=GC.CollectionCount(0)-gc;
            process.Refresh();Array.Sort(times);
            Console.WriteLine("Rhythm={0} audio={1}s elapsed={2:F3}s CPU={3:F4}s oneCore={4:F3}% system={5:F4}% WS={6:F2}MiB private={7:F2}MiB p95={8:F1}us gen0={9} EQ={10} vocal={11} p99={12:F1}us max={13:F1}us",
                enabled,seconds,sw.Elapsed.TotalSeconds,used,used*100/seconds,used*100/seconds/Environment.ProcessorCount,
                process.WorkingSet64/1048576.0,process.PrivateMemorySize64/1048576.0,
                times[times.Length*95/100]*1000000.0/Stopwatch.Frequency,collections,balance,vocal,
                times[times.Length*99/100]*1000000.0/Stopwatch.Frequency,times[times.Length-1]*1000000.0/Stopwatch.Frequency);
        }
        return 0;
    }
}
