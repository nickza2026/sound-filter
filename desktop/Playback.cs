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
        public static ISampleProvider Decode(string path,double seconds,out WaveStream file) {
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
        public void Start(string path,AudioDevice speakers,AudioDevice source,double seconds,bool paused) {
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
            Processor=new Dsp(input,controls);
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
