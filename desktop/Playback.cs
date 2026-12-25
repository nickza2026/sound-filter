using System;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SoundFilter {
    public sealed class Playback : IDisposable {
        readonly Controls controls;
        readonly Action<Playback,Exception> ended;
        readonly Action<string> report;
        WaveOutEvent output;
        WaveInEvent capture;
        WaveStream file;
        bool started,recording,disposed;
        double offset;
        public Dsp Processor {get; private set;}
        public double Duration {get; private set;}
        public bool Live { get { return capture!=null; } }
        public bool Paused { get; private set; }
        public double Position {
            get { return output==null?0:offset+output.GetPosition()/(double)output.OutputWaveFormat.AverageBytesPerSecond; }
        }
        public Playback(Controls controls,Action<Playback,Exception> ended,Action<string> report) {
            this.controls=controls; this.ended=ended;this.report=report;
        }
        public const string SampleName="เพลงตัวอย่าง · Sound Filter.wav";
        // A short, deliberately mellow instrumental for A/B listening, generated only on request.
        static WaveStream Sample(){
            const int rate=44100,beat=26460;
            var pcm=new byte[beat*32*2];
            int[] melody={69,72,76,74,71,67,62,65,64,67,71,74,72,69,67,64};
            int[] roots={38,31,36,33};
            var random=new Random(17);
            double smooth=0;
            for(int k=0;k<32;k++){
                double pitch=440*Math.Pow(2,(melody[k%16]-69)/12.0);
                double bass=440*Math.Pow(2,(roots[k%16/4]-69)/12.0);
                for(int j=0;j<beat;j++){
                    double t=j/(double)rate,w=2*Math.PI*t,phase=w*pitch;
                    double lead=Math.Sin(phase)+.4*Math.Sin(2*phase)+.22*Math.Sin(5*phase)+.16*Math.Sin(6*phase);
                    double x=.13*lead*Math.Exp(-5*t)+.18*Math.Sin(w*bass)*Math.Exp(-4*t);
                    x+=(k%2==0?.25*Math.Sin(w*58):.11*(random.NextDouble()*2-1))*Math.Exp(-20*t);
                    smooth+=.22*(x-smooth);
                    int n=(k*beat+j)*2;
                    short value=(short)(smooth*32767*Math.Min(1,Math.Min(j,beat-j)/180.0));
                    pcm[n]=(byte)value;pcm[n+1]=(byte)(value>>8);
                }
            }
            return new RawSourceWaveStream(new MemoryStream(pcm),new WaveFormat(rate,16,1));
        }
        public static ISampleProvider Decode(string path,double seconds,out WaveStream file) {
            if(path==SampleName){
                file=Sample();
                if(seconds>0)file.CurrentTime=TimeSpan.FromSeconds(seconds);
                return Stereo(file);
            }
            if(!File.Exists(path)) throw new IOException("ไม่พบไฟล์ ตรวจสอบแฟลชไดรฟ์");
            switch(Path.GetExtension(path).ToLowerInvariant()){
                case ".wav":file=new WaveFileReader(path);break;
                case ".flac":file=new Flac(path);break;
                default:file=new MediaFoundationReader(path);break;
            }
            if(seconds>0) file.CurrentTime=TimeSpan.FromSeconds(seconds);
            return Stereo(file);
        }
        static ISampleProvider Stereo(IWaveProvider input) {
            ISampleProvider samples=input.ToSampleProvider();
            if(samples.WaveFormat.Channels==1) samples=samples.ToStereo(1,1);
            if(samples.WaveFormat.Channels!=2) throw new NotSupportedException("รองรับเสียงโมโนและสเตอริโอ");
            int rate=samples.WaveFormat.SampleRate;
            if(rate!=44100 && rate!=48000) samples=new WdlResamplingSampleProvider(samples,48000);
            return samples;
        }
        public void Start(string path,AudioDevice speakers,AudioDevice source,double seconds,bool paused,bool direct=false) {
            ISampleProvider input;
            if(path!=null) {
                input=Decode(path,seconds,out file);
                offset=seconds;
                Duration=file.TotalTime.TotalSeconds;
            } else {
                if(source==null || String.IsNullOrEmpty(source.Id) || String.IsNullOrEmpty(speakers.Id))
                    throw new IOException("ระบุอุปกรณ์ Live ไม่ได้ • กด ↻ แล้วเลือกอินพุตและลำโพงใหม่");
                var cable=source.Resolve(true);
                if(!IsCable(cable.Name) || IsCable(speakers.Name))
                    throw new IOException("เลือก CABLE Output เป็นทางเข้า และลำโพงจริงเป็นทางออก");
                capture=new WaveInEvent { DeviceNumber=cable.Index,WaveFormat=new WaveFormat(48000,16,2), BufferMilliseconds=20,NumberOfBuffers=3 };
                var ring=new BufferedWaveProvider(capture.WaveFormat) {BufferDuration=TimeSpan.FromMilliseconds(220),DiscardOnBufferOverflow=true,ReadFully=true};
                capture.DataAvailable+=(s,e)=>ring.AddSamples(e.Buffer,0,e.BytesRecorded);
                capture.RecordingStopped+=(s,e)=>{
                    recording=false;
                    if(!disposed) ended(this,e.Exception??new IOException("อินพุตหยุดทำงาน"));
                    else Release(capture.Dispose);
                };
                input=Stereo(ring);
            }
            Processor=new Dsp(input,controls,Live,direct);
            var device=speakers.Resolve(false);
            if(Live && IsCable(device.Name))throw new IOException("เลือกช่องลำโพงจริงเพื่อป้องกันเสียงวน");
            output=new WaveOutEvent {DeviceNumber=device.Index,DesiredLatency=Live?90:140,NumberOfBuffers=3};
            output.PlaybackStopped+=(s,e)=>{
                started=false;
                if(!disposed) ended(this,e.Exception);
                else FreeOutput();
            };
            output.Init(Processor.ToWaveProvider16());
            if(Live) { capture.StartRecording(); recording=true; }
            Paused=paused;
            if(!paused) Play();
        }
        public static bool IsCable(string name) { return name.IndexOf("CABLE",StringComparison.OrdinalIgnoreCase)>=0; }
        public void Play() { output.Play(); started=true; Paused=false; }
        public void Pause() { output.Pause(); Paused=true; }
        void Release(Action close) {
            try { close(); }
            catch(Exception e) { report("อุปกรณ์เสียงขัดข้อง • กดค้นหาอุปกรณ์ใหม่ • "+e.Message); }
        }
        void FreeOutput() {
            if(output!=null) {Release(output.Dispose);output=null;}
            if(file!=null) {Release(file.Dispose); file=null;}
        }
        public void Dispose() {
            if(disposed)return;
            disposed=true;
            // The stopped callbacks run on the creating dispatcher after the worker exits.
            if(capture!=null) {
                if(recording) Release(capture.StopRecording);
                else Release(capture.Dispose);
            }
            if(started) Release(output.Stop);
            else FreeOutput();
        }
    }
}
