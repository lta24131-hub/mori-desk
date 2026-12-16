using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace QingJie {
    // A paired, CPU-only component. The embedded inventory identifies a release
    // build even when files are damaged: never send its local jobs to a website.
    internal static class LocalTranslation {
        const string Resource="QingJie.VerifiedTranslatorManifest.json";
        internal static readonly bool Bundled=typeof(LocalTranslation).Assembly.GetManifestResourceInfo(Resource)!=null;
        internal static string ForCapture(string configured){
            return Bundled&&configured=="tencent"?"local":configured;
        }
        static readonly string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"translator-engine");
        static readonly SemaphoreSlim gate=new SemaphoreSlim(1,1);
        static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);
        static readonly Timer idle=new Timer(ReleaseIdle,null,Timeout.Infinite,Timeout.Infinite);
        static long lastUse;
        static Process worker;
        internal sealed class Inventory {
            public int Schema {get;set;}
            public Entry[] Files {get;set;}
        }
        internal sealed class Entry {
            public string Path {get;set;}
            public long Bytes {get;set;}
            public string Sha256 {get;set;}
        }

        internal static void Verify(string folder,Stream manifest,CancellationToken cancel){
            if(manifest==null||manifest.Length>2097152)throw new InvalidDataException();
            Inventory inventory;
            using(var reader=new StreamReader(manifest,utf8))
                inventory=new JavaScriptSerializer().Deserialize<Inventory>(reader.ReadToEnd());
            if(inventory==null||inventory.Schema!=1||inventory.Files==null||inventory.Files.Length==0)throw new InvalidDataException();
            var files=inventory.Files.ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);
            var dirs=new Stack<DirectoryInfo>();
            dirs.Push(new DirectoryInfo(folder));
            int prefix=Path.GetFullPath(folder).TrimEnd('\\').Length+1;
            var buffer=new byte[131072];
            using(var hash=new SHA256Cng()){
                while(dirs.Count>0){
                    var directory=dirs.Pop();
                    if((directory.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                    foreach(var item in directory.EnumerateFileSystemInfos()){
                        cancel.ThrowIfCancellationRequested();
                        if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                        var child=item as DirectoryInfo;
                        if(child!=null){dirs.Push(child);continue;}
                        var name=item.FullName.Substring(prefix).Replace('\\','/');
                        if(name=="component.json")continue;
                        Entry expected;
                        if(!files.TryGetValue(name,out expected)||((FileInfo)item).Length!=expected.Bytes)
                            throw new InvalidDataException();
                        using(var input=File.OpenRead(item.FullName)){
                            hash.Initialize();
                            int n;
                            while((n=input.Read(buffer,0,buffer.Length))>0){
                                cancel.ThrowIfCancellationRequested();
                                hash.TransformBlock(buffer,0,n,null,0);
                            }
                            hash.TransformFinalBlock(buffer,0,0);
                            if(!string.Equals(BitConverter.ToString(hash.Hash).Replace("-",""),expected.Sha256,StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException();
                        }
                        files.Remove(name);
                    }
                }
            }
            if(files.Count!=0)throw new InvalidDataException();
        }

        static Process Start(CancellationToken cancel){
            try{
                using(var manifest=typeof(LocalTranslation).Assembly.GetManifestResourceStream(Resource))
                    Verify(root,manifest,cancel);
            }catch(OperationCanceledException){throw;}
            catch(Exception ex){throw new InvalidOperationException("内置翻译组件缺失或校验失败，请重新安装完整版本。没有联网。",ex);}
            cancel.ThrowIfCancellationRequested();
            var info=new ProcessStartInfo(Path.Combine(root,"runtime","python.exe"),"-I -B -S worker.py"){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=utf8,StandardErrorEncoding=utf8
            };
            var process=Process.Start(info);
            // Drain diagnostics without persisting the source, prompts or model paths.
            try{process.BeginErrorReadLine();return process;}
            catch{Kill(process);process.Dispose();throw;}
        }

        // Only the owner of gate may change worker. A cancellation callback
        // targets the instance which owns its request, never its successor.
        static void Kill(Process p){
            try{if(!p.HasExited)p.Kill();}
            catch(InvalidOperationException){}
            catch(System.ComponentModel.Win32Exception){}
        }
        static void Stop(){
            if(worker==null)return;
            var old=worker;worker=null;
            Kill(old);
            old.Dispose();
        }
        static void ReleaseIdle(object state){
            if(!gate.Wait(0))return;
            try{
                if(worker==null)return;
                long left=45000-(Stopwatch.GetTimestamp()-lastUse)*1000/Stopwatch.Frequency;
                if(left>0)idle.Change((int)left,Timeout.Infinite);
                else Stop();
            }finally{gate.Release();}
        }
        internal static string[] Parse(string json,int count){
            if(string.IsNullOrEmpty(json)||json.Length>1048576)throw new InvalidDataException();
            var reply=new JavaScriptSerializer().Deserialize<Dictionary<string,string[]>>(json);
            string[] values;
            if(reply==null||!reply.TryGetValue("translations",out values)||values==null||
               values.Length!=count||values.Any(string.IsNullOrWhiteSpace))throw new InvalidDataException();
            return values;
        }
        // Resolve common literal device terms only with matching source evidence.
        // Keep personal names, other languages and prose about people intact.
        internal static string DeviceVocabulary(string source,string result){
            if(!Regex.IsMatch(source,@"\bBluetooth\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return result;
            result=Regex.Replace(result,@"(?<![a-zA-Z0-9_])Bluetooth(?![a-zA-Z0-9_])","蓝牙",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            result=Regex.Replace(result,@"蓝牙 +(?=[\u3400-\u9fff])","蓝牙");
            if(Regex.IsMatch(source,@"\b(?:caixas?\s+de\s+som|sound\s*boxes|sound\s*box|loudspeakers?|enceintes?|cajas?\s+de\s+sonido|Lautsprecher)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                result=Regex.Replace(result,@"音频(?:盒子?|箱)|声音(?:盒子?|箱|框)","音箱");
            return result;
        }
        static string[] Request(string[] texts,string target,CancellationToken cancel){
            cancel.ThrowIfCancellationRequested();
            var data=utf8.GetBytes(new JavaScriptSerializer().Serialize(new {texts=texts,target=target})+"\n");
            if(data.Length>400000)throw new InvalidOperationException("请缩小选区后再翻译。");
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                deadline.CancelAfter(TimeSpan.FromSeconds(90));
                try{
                    if(worker!=null&&worker.HasExited)Stop();
                    if(worker==null)worker=Start(deadline.Token);
                    var active=worker;
                    using(deadline.Token.Register(()=>Kill(active))){
                        var input=active.StandardInput.BaseStream;
                        input.Write(data,0,data.Length);
                        input.Flush();
                        var values=Parse(active.StandardOutput.ReadLine(),texts.Length);
                        deadline.Token.ThrowIfCancellationRequested();
                        return values;
                    }
                }catch(Exception ex){
                    Stop();
                    cancel.ThrowIfCancellationRequested();
                    if(deadline.IsCancellationRequested)throw new TimeoutException();
                    if(ex is InvalidOperationException&&ex.InnerException!=null)throw;
                    throw new InvalidOperationException("本机翻译没有生成完整译文。请缩小选区重试，或手动选择其他服务。没有联网。",ex);
                }
            }
        }
        internal static async Task<string[]> Translate(IList<string> texts,string target,CancellationToken cancel){
            cancel.ThrowIfCancellationRequested();
            Translation.TargetLanguage(target);
            var copy=texts.ToArray();
            if(copy.Sum(t=>t.Length)>50000)throw new InvalidOperationException("请分区域翻译。");
            await gate.WaitAsync(cancel).ConfigureAwait(false);
            try{
                idle.Change(Timeout.Infinite,Timeout.Infinite);
                var result=await Task.Run(()=>Request(copy,target,cancel),cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if(target=="zh")for(int i=0;i<result.Length;i++)result[i]=DeviceVocabulary(copy[i],result[i]);
                return result;
            }finally{
                lastUse=Stopwatch.GetTimestamp();
                idle.Change(45000,Timeout.Infinite);
                gate.Release();
            }
        }
    }
}
