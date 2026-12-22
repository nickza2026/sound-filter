using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace SoundFilter {
    internal sealed class Update {
        const string Repo="nickza2026/sound-filter";
        const string Api="https://api.github.com/repos/"+Repo+"/releases/latest";
        public const string Releases="https://github.com/"+Repo+"/releases";
        const int MaxZip=32*1024*1024, MaxExpanded=96*1024*1024;
        internal static readonly string[] Files={"SoundFilter.exe","NAudio.dll","SoundFlac.dll",
            "SoundVideo.dll","NAudio-License.txt","README.md","ThirdParty.txt"};

        [DataContract] sealed class Release {
            [DataMember(IsRequired=true)] public string tag_name {get;set;}
            [DataMember(IsRequired=true)] public bool prerelease {get;set;}
            [DataMember(IsRequired=true)] public bool draft {get;set;}
            [DataMember] public Asset[] assets {get;set;}
        }
        [DataContract] sealed class Asset {
            [DataMember] public string name {get;set;}
            [DataMember] public string browser_download_url {get;set;}
            [DataMember] public string digest {get;set;}
            [DataMember] public long size {get;set;}
        }
        public readonly Version Version;
        readonly Asset asset;
        Update(Version version,Asset file){Version=version;asset=file;}

        internal static Update Parse(byte[] metadata,Version current){
            Release release;
            using(var input=new MemoryStream(metadata))
                release=(Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(input);
            Version next;
            if(release==null || release.draft || release.prerelease || String.IsNullOrEmpty(release.tag_name) ||
               !Version.TryParse(release.tag_name.Substring(1),out next) || next.Build<0 ||
               next.Revision!=-1 || release.tag_name!="v"+next)
                throw new InvalidDataException("ข้อมูลรุ่นบน GitHub ไม่ถูกต้อง");
            if(next<=current)return null;
            string name="Sound-Filter-Desktop-"+next+"-x64.zip";
            var files=(release.assets??new Asset[0]).Where(a=>a!=null && a.name==name).ToArray();
            if(files.Length!=1 || files[0].browser_download_url!=Releases+"/download/v"+next+"/"+name ||
               files[0].size<1 || files[0].size>MaxZip || files[0].digest==null ||
               !System.Text.RegularExpressions.Regex.IsMatch(files[0].digest,@"\Asha256:[0-9a-f]{64}\z"))
                throw new InvalidDataException("ไม่พบชุดอัปเดต x64 ที่มีข้อมูลตรวจสอบครบ");
            return new Update(next,files[0]);
        }

        static void CopyBounded(Stream source,Stream destination,long limit){
            byte[] buffer=new byte[32768];
            int n;
            while((n=source.Read(buffer,0,buffer.Length))>0){
                limit-=n;
                if(limit<0)throw new InvalidDataException("ขนาดเกินกำหนด");
                destination.Write(buffer,0,n);
            }
        }
        static byte[] Fetch(string url,int limit){
            // Retain OS defaults on modern .NET, require TLS 1.2 on older runtimes.
            if((int)ServicePointManager.SecurityProtocol!=0)ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            var uri=new Uri(url);
            for(int redirects=0;redirects<=3;redirects++){
                var request=(HttpWebRequest)WebRequest.Create(uri);
                request.UserAgent="SoundFilter-Desktop";
                request.AllowAutoRedirect=false;
                request.Timeout=request.ReadWriteTimeout=15000;
                using(var response=(HttpWebResponse)request.GetResponse()){
                    if((int)response.StatusCode>=300 && (int)response.StatusCode<400){
                        uri=new Uri(uri,response.Headers["Location"]);
                        if(uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo!="" ||
                            (uri.Host!="release-assets.githubusercontent.com" && uri.Host!="objects.githubusercontent.com"))
                            throw new InvalidDataException("ปลายทางดาวน์โหลดไม่ถูกต้อง");
                        continue;
                    }
                    if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>limit)
                        throw new InvalidDataException("ดาวน์โหลดไม่สำเร็จ");
                    using(var memory=new MemoryStream())
                    using(var stream=response.GetResponseStream()){
                        CopyBounded(stream,memory,limit);
                        return memory.ToArray();
                    }
                }
            }
            throw new InvalidDataException("เปลี่ยนปลายทางหลายครั้งเกินไป");
        }
        internal static Update Check(Version current){
            return Parse(Fetch(Api,1024*1024),current);
        }
        internal string Download(string root){
            return Install(root,Fetch(asset.browser_download_url,(int)asset.size));
        }
        static bool SameFile(string staged,string existing){
            var info=new FileInfo(existing);
            if(!info.Exists || (info.Attributes & FileAttributes.ReparsePoint)!=0 ||
               info.Length!=new FileInfo(staged).Length)return false;
            using(var sha=SHA256.Create())
            using(var a=File.OpenRead(staged))
            using(var b=File.OpenRead(existing))
                return sha.ComputeHash(a).SequenceEqual(sha.ComputeHash(b));
        }
        internal string Install(string root,byte[] data){
            using(var sha=SHA256.Create()){
                string digest="sha256:"+BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
                if(data.LongLength!=asset.size || digest!=asset.digest)
                    throw new InvalidDataException("ไฟล์ไม่ตรงกับ SHA-256 หรือขนาดที่ GitHub ระบุ");
            }
            // Stage on the same volume. Only promote a complete, verified portable bundle.
            string stage=Path.Combine(root,".staging-"+Guid.NewGuid().ToString("N"));
            string final=Path.Combine(root,"v"+Version);
            Directory.CreateDirectory(stage);
            try{
                var expected=new HashSet<string>(Files,StringComparer.Ordinal);
                long remaining=MaxExpanded;
                using(var zip=new ZipArchive(new MemoryStream(data),ZipArchiveMode.Read)){
                    foreach(var entry in zip.Entries){
                        if(!expected.Remove(entry.FullName) || entry.Length<=0 || entry.Length>remaining)
                            throw new InvalidDataException("พบไฟล์ผิดรูปแบบในชุดอัปเดต");
                        remaining-=entry.Length;
                        using(var output=new FileStream(Path.Combine(stage,entry.FullName),FileMode.CreateNew))
                        using(var input=entry.Open()){
                            CopyBounded(input,output,entry.Length);
                            if(output.Length!=entry.Length)throw new InvalidDataException("ไฟล์ไม่สมบูรณ์");
                        }
                    }
                }
                if(expected.Count!=0 || FileVersionInfo.GetVersionInfo(Path.Combine(stage,Files[0])).ProductVersion!=Version.ToString())
                    throw new InvalidDataException("ไฟล์ไม่ครบหรือเลขรุ่นไม่ตรงกับ Release");
                if(Directory.Exists(final)){
                    // A previously downloaded version may have been left after a cancelled restart.
                    if((File.GetAttributes(final) & FileAttributes.ReparsePoint)!=0 ||
                       Directory.GetFileSystemEntries(final).Length!=Files.Length ||
                       Files.Any(f=>!SameFile(Path.Combine(stage,f),Path.Combine(final,f))))
                        throw new IOException("มีโฟลเดอร์รุ่นนี้อยู่แล้ว โปรดตรวจสอบ "+final);
                }else Directory.Move(stage,final);
                return Path.Combine(final,Files[0]);
            }finally{
                if(Directory.Exists(stage))Directory.Delete(stage,true);
            }
        }
    }
}
