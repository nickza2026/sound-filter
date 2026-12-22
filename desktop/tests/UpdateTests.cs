using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SoundFilter;

class UpdateTests {
    static string Manifest(string version,byte[] data){
        string name="Sound-Filter-Desktop-"+version+"-x64.zip";
        string digest;
        using(var hash=SHA256.Create())digest=BitConverter.ToString(hash.ComputeHash(data)).Replace("-","").ToLowerInvariant();
        return "{\"tag_name\":\"v"+version+"\",\"prerelease\":false,\"draft\":false,\"assets\":[{\"name\":\""+name+
            "\",\"digest\":\"sha256:"+digest+"\",\"size\":"+data.Length+",\"browser_download_url\":\""+
            Update.Releases+"/download/v"+version+"/"+name+"\"}]}";
    }
    static Update Parse(string json,string current="0.0.0"){
        return Update.Parse(Encoding.UTF8.GetBytes(json),new Version(current));
    }
    static void Reject(Action action){
        try{action();}catch(InvalidDataException){return;}
        throw new Exception("Expected rejection");
    }
    static byte[] BadZip(params string[] names){
        using(var stream=new MemoryStream()){
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)){
                foreach(string name in names)using(var dest=zip.CreateEntry(name).Open())dest.WriteByte(42);
            }
            return stream.ToArray();
        }
    }
    static int Main(string[] args){
        string root=Path.Combine(Path.GetTempPath(),"SoundFilterCheck-"+Guid.NewGuid().ToString("N"));
        try {
            string version=args[1];
            if(args[0]=="--online"){
                var remote=Update.Check(new Version("0.0.0"));
                if(remote==null || remote.Version.ToString()!=version)throw new Exception("Release mismatch");
                Console.WriteLine("PASS GitHub download "+remote.Download(root));
                return 0;
            }
            byte[] data=File.ReadAllBytes(args[0]);
            string json=Manifest(version,data);
            if(Parse(json,version)!=null || Parse(json,"999.0.0")!=null ||
               Parse(Manifest("0.5.10",data),"0.5.9")==null)throw new Exception("version comparison");
            Reject(()=>Parse(json.Replace("false","true")));
            Reject(()=>Parse(json.Replace("x64.zip","arm.zip")));
            Reject(()=>Parse(json.Replace("https://github.com","https://example.org")));
            Reject(()=>Parse(json.Replace("sha256:","")));
            var update=Parse(json);
            data[10]^=1;
            Reject(()=>update.Install(root,data));
            data[10]^=1;
            foreach(var malformed in new[]{BadZip("../example"),BadZip("NAudio.dll"),BadZip("README.md","README.md")}){
                Reject(()=>Parse(Manifest(version,malformed)).Install(root,malformed));
            }
            Reject(()=>Parse(Manifest("999.0.0",data)).Install(root,data));
            if(Directory.GetFileSystemEntries(root).Length!=0)throw new Exception("partial files left");
            string path=update.Install(root,data);
            if(path!=update.Install(root,data))throw new Exception("reuse");
            using(var process=Process.Start(new ProcessStartInfo(path,"--check-ui"){
                WorkingDirectory=Path.GetDirectoryName(path),UseShellExecute=false,CreateNoWindow=true})){
                if(!process.WaitForExit(20000) || process.ExitCode!=0)throw new Exception("Packaged UI failed");
            }
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(path),"unexpected.txt"),"preserve");
            try{update.Install(root,data);throw new Exception("unexpected folder contents");}catch(IOException){}
            Console.WriteLine("PASS release metadata, digest, archive checks, staging, packaged UI");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
