using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace SoundFilter {
    public sealed class AudioDevice {
        public readonly int Index;
        public readonly string Name,Id;
        public AudioDevice(int index,string name,string id){Index=index;Name=name;Id=id;}
        public override string ToString(){return MainCapture?"CABLE Output · VB-Audio":Name;}

        [DllImport("winmm.dll")] static extern int waveOutMessage(IntPtr id,uint msg,IntPtr data,IntPtr size);
        [DllImport("winmm.dll")] static extern int waveInMessage(IntPtr id,uint msg,IntPtr data,IntPtr size);
        static int Query(bool input,int index,uint message,IntPtr buffer,int length){
            return input ? waveInMessage((IntPtr)index,message,buffer,(IntPtr)length)
                         : waveOutMessage((IntPtr)index,message,buffer,(IntPtr)length);
        }
        // WinMM device numbers can change when a Bluetooth device reconnects.
        static string Endpoint(bool input,int index){
            IntPtr size=Marshal.AllocHGlobal(4);
            try {
                if(Query(input,index,0x812,size,0)!=0)return null;
                int bytes=Marshal.ReadInt32(size);
                if(bytes<4 || bytes>65536 || bytes%2!=0)return null;
                IntPtr buffer=Marshal.AllocHGlobal(bytes);
                try {
                    if(Query(input,index,0x811,buffer,bytes)!=0)return null;
                    return Marshal.PtrToStringUni(buffer,bytes/2).TrimEnd('\0');
                } finally {Marshal.FreeHGlobal(buffer);}
            } finally {Marshal.FreeHGlobal(size);}
        }
        public static List<AudioDevice> Scan(bool input){
            int count=input?WaveIn.DeviceCount:WaveOut.DeviceCount;
            var devices=new List<AudioDevice>();
            for(int i=0;i<count;i++){
                string name=input?WaveIn.GetCapabilities(i).ProductName:WaveOut.GetCapabilities(i).ProductName;
                devices.Add(new AudioDevice(i,name,Endpoint(input,i)));
            }
            return devices;
        }
        public static AudioDevice Match(IEnumerable<AudioDevice> devices,string id,string name){
            var matches=devices.Where(d=>string.IsNullOrEmpty(id)?d.Name==name:
                string.Equals(id,d.Id,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length==1?matches[0]:null;
        }
        public AudioDevice Resolve(bool input){
            var match=Match(Scan(input),Id,Name);
            if(match==null)throw new IOException((input?"ไม่พบอินพุตเดิม":"ไม่พบลำโพงเดิม")+" • กด ↻ แล้วเลือกอีกครั้ง");
            return match;
        }
        public static AudioDevice DefaultOutput(List<AudioDevice> devices){
            try{
                using(var api=new MMDeviceEnumerator())
                using(var d=api.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia)){
                    var active=Match(devices,d.ID,null);
                    if(active!=null && !Playback.IsCable(active.Name))return active;
                }
            }catch(COMException){}
            return null;
        }
        public bool MainCapture {get{return Name.StartsWith("CABLE Output (VB-Audio",StringComparison.OrdinalIgnoreCase);}}
        public static string BrowserDestination(AudioDevice capture,IEnumerable<AudioDevice> outputs){
            var candidates=outputs.Where(d=>d.Name.StartsWith("CABLE Input (VB-Audio",StringComparison.OrdinalIgnoreCase)).ToList();
            if(capture==null || !capture.MainCapture || candidates.Count!=1 || string.IsNullOrEmpty(candidates[0].Id))
                throw new IOException("โหมดอัตโนมัติต้องใช้ CABLE Input และ CABLE Output ของ VB-Audio");
            return candidates[0].Id;
        }
    }
}
