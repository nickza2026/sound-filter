using System;
using System.Runtime.InteropServices;

namespace SoundFilter {
    public interface IAppAudioPolicy {
        string Read(int pid,int role);
        void Write(int pid,int role,string endpoint);
    }

    // Optional Windows per-application output preference. The OS does not expose
    // a supported setter on Windows 7. Only activate the known WinRT interfaces.
    // ABI reference: github.com/File-New-Project/EarTrumpet, IAudioPolicyConfigFactory.
    public sealed class AppAudioPolicy : IAppAudioPolicy, IDisposable {
        [DllImport("combase.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
        static extern int WindowsCreateString(string value,int length,out IntPtr handle);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr handle);
        [DllImport("combase.dll")] static extern IntPtr WindowsGetStringRawBuffer(IntPtr handle,out int length);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name,ref Guid iid,out IntPtr ptr);

        delegate int SetOutput(IntPtr factory,int pid,int flow,int role,IntPtr id);
        delegate int GetOutput(IntPtr factory,int pid,int flow,int role,out IntPtr id);
        IntPtr factory;
        readonly SetOutput set;
        readonly GetOutput get;
        public static bool Available(){
            try {using(var test=new AppAudioPolicy())return true;}
            catch(Exception){return false;}
        }
        static IntPtr HString(string value){
            if(string.IsNullOrEmpty(value))return IntPtr.Zero;
            IntPtr result;
            Marshal.ThrowExceptionForHR(WindowsCreateString(value,value.Length,out result));
            return result;
        }
        public static string RenderPath(string id){
            return @"\\?\SWD#MMDEVAPI#"+id+"#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        }
        public AppAudioPolicy(){
            IntPtr name=HString("Windows.Media.Internal.AudioPolicyConfig");
            try{
                Guid iid=new Guid("ab3d4648-e242-459f-b02f-541c70306324");
                if(RoGetActivationFactory(name,ref iid,out factory)<0){
                    iid=new Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258");
                    Marshal.ThrowExceptionForHR(RoGetActivationFactory(name,ref iid,out factory));
                }
                // IInspectable (6 slots) followed by 19 unrelated policy methods.
                IntPtr table=Marshal.ReadIntPtr(factory);
                set=(SetOutput)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table,25*IntPtr.Size),typeof(SetOutput));
                get=(GetOutput)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table,26*IntPtr.Size),typeof(GetOutput));
            } catch { Dispose(); throw; }
            finally { WindowsDeleteString(name); }
        }
        public string Read(int pid,int role){
            IntPtr value;
            int hr=get(factory,pid,0,role,out value);
            Marshal.ThrowExceptionForHR(hr);
            if(value==IntPtr.Zero)return null;
            try {
                int length;
                var raw=WindowsGetStringRawBuffer(value,out length);
                return length==0?null:Marshal.PtrToStringUni(raw,length);
            } finally {WindowsDeleteString(value);}
        }
        public void Write(int pid,int role,string endpoint){
            IntPtr value=HString(endpoint);
            try {Marshal.ThrowExceptionForHR(set(factory,pid,0,role,value));}
            finally {if(value!=IntPtr.Zero)WindowsDeleteString(value);}
        }
        public void Dispose(){if(factory!=IntPtr.Zero){Marshal.Release(factory);factory=IntPtr.Zero;}}
    }
}
