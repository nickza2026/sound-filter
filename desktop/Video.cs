using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SoundFilter {
    // A dedicated reader decodes only video. UI owns the bitmap and sound card clock.
    sealed class Video : IDisposable {
        [DllImport("SoundVideo.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int video_open(string path,long target,out IntPtr handle,out int width,out int height);
        [DllImport("SoundVideo.dll")] static extern int video_next(IntPtr handle,IntPtr buffer,int length,out long pts);
        [DllImport("SoundVideo.dll")] static extern void video_close(IntPtr handle);
        volatile bool closed;
        long clock;
        readonly Dispatcher ui;
        public Video(string path,double start,Action<WriteableBitmap> display,Action<string> error){
            ui=Dispatcher.CurrentDispatcher;
            Sync(start);
            var worker=new Thread(()=>Decode(path,display,error)) { IsBackground=true,Name="MP4 video" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }
        public void Sync(double seconds){Interlocked.Exchange(ref clock,(long)(seconds*10000000));}
        void Decode(string path,Action<WriteableBitmap> display,Action<string> error) {
            IntPtr handle=IntPtr.Zero,buffer=IntPtr.Zero;
            try {
                int width,height;
                Marshal.ThrowExceptionForHR(video_open(path,Math.Max(0,Interlocked.Read(ref clock)),out handle,out width,out height));
                int bytes=checked(width*height*4);
                buffer=Marshal.AllocHGlobal(bytes);
                WriteableBitmap frame=null;
                while(!closed) {
                    long pts;
                    int hr=video_next(handle,buffer,bytes,out pts);
                    Marshal.ThrowExceptionForHR(hr);
                    if(hr!=0)break;
                    while(!closed && pts>Interlocked.Read(ref clock)+100000)Thread.Sleep(6);
                    if(closed)break;
                    if(pts+1200000<Interlocked.Read(ref clock))continue;
                    ui.Invoke(DispatcherPriority.Render,new Action(()=>{
                        if(closed)return;
                        if(frame==null){
                            frame=new WriteableBitmap(width,height,96,96,PixelFormats.Bgr32,null);
                            display(frame);
                        }
                        frame.WritePixels(new Int32Rect(0,0,width,height),buffer,bytes,width*4);
                    }));
                }
            } catch(Exception ex) {
                if(!closed && !ui.HasShutdownStarted)ui.BeginInvoke(new Action(()=>{if(!closed)error(ex.Message);}));
            } finally {
                if(buffer!=IntPtr.Zero)Marshal.FreeHGlobal(buffer);
                if(handle!=IntPtr.Zero)video_close(handle);
            }
        }
        public void Dispose(){closed=true;}
    }
}
