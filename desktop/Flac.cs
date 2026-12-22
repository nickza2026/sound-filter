using System;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace SoundFilter {
    sealed class Flac : WaveStream {
        [DllImport("SoundFlac.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
        static extern IntPtr sf_open(string path,out int rate,out int channels,out long frames);
        [DllImport("SoundFlac.dll")] static extern int sf_read(IntPtr handle,[Out] float[] samples,int frames);
        [DllImport("SoundFlac.dll")] static extern int sf_seek(IntPtr handle,long frame);
        [DllImport("SoundFlac.dll")] static extern void sf_close(IntPtr handle);
        IntPtr handle;
        readonly WaveFormat format;
        readonly long length;
        long position;
        float[] samples=new float[256];
        public Flac(string path) {
            int rate,channels;long frames;
            handle=sf_open(path,out rate,out channels,out frames);
            if(handle==IntPtr.Zero)throw new InvalidDataException("อ่าน FLAC ไม่ได้");
            if(rate<8000 || rate>384000 || channels<1 || channels>2){
                Dispose(); throw new NotSupportedException("รองรับ FLAC โมโนหรือสเตอริโอ 8–384 kHz");
            }
            format=WaveFormat.CreateIeeeFloatWaveFormat(rate,channels);
            length=frames*format.BlockAlign;
        }
        public override WaveFormat WaveFormat { get {return format;} }
        public override long Length { get {return length;} }
        public override long Position {
            get {return position;}
            set {
                long frame=value/format.BlockAlign;
                if(frame<0 || sf_seek(handle,frame)==0)throw new IOException("เลื่อนเพลงไม่ได้");
                position=frame*format.BlockAlign;
            }
        }
        public override int Read(byte[] buffer,int offset,int count){
            if(handle==IntPtr.Zero)throw new ObjectDisposedException("FLAC");
            if(samples.Length<count/4)samples=new float[count/4];
            int bytes=sf_read(handle,samples,count/format.BlockAlign)*format.BlockAlign;
            Buffer.BlockCopy(samples,0,buffer,offset,bytes);
            position+=bytes;return bytes;
        }
        protected override void Dispose(bool disposing){
            if(handle!=IntPtr.Zero){sf_close(handle);handle=IntPtr.Zero;}
            base.Dispose(disposing);
        }
    }
}
