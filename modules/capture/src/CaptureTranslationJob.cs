using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace QingJie {
    internal enum CapturePhase { Reading, Preparing, Translating, Composing }

    // A deadline is scoped to one stage. Detach even if a vendor ignores the
    // request to stop. Never pass a late result back into the screenshot.
    internal static class CaptureDeadline {
        internal static async Task<T> Run<T>(Func<CancellationToken,Task<T>> start,
            CancellationToken owner,int milliseconds) {
            owner.ThrowIfCancellationRequested();
            using(var work=CancellationTokenSource.CreateLinkedTokenSource(owner))
            using(var alarm=CancellationTokenSource.CreateLinkedTokenSource(owner)){
                var pending=start(work.Token);
                if(!pending.IsCompleted){
                    var timeout=Task.Delay(milliseconds,alarm.Token);
                    if(await Task.WhenAny(pending,timeout)!=pending){
                        Observe(pending);
                        work.Cancel();
                        owner.ThrowIfCancellationRequested();
                        throw new TimeoutException();
                    }
                    alarm.Cancel();
                }
                owner.ThrowIfCancellationRequested();
                return await pending;
            }
        }
        static void Observe(Task pending){
            pending.ContinueWith(task=>GC.KeepAlive(task.Exception),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
    }

    // Keep paragraphs in reading order. A new crop, provider or target owns a
    // different job. Retry only the missing batches of the current job.
    internal sealed class CaptureTranslationJob {
        internal readonly string Provider,Target;
        readonly string[] source,answers;
        readonly HashSet<int> suppliedPeriods=new HashSet<int>();
        internal int Count { get { return source.Length; } }
        internal int Completed { get { return answers.Count(s=>s!=null); } }
        internal string Preview { get {
            for(int i=0;i<source.Length;i++)if(answers[i]!=null&&answers[i]!=source[i])return answers[i];
            return null;
        }}
        internal CaptureTranslationJob(IList<string> texts,string target,string provider,IList<TranslationRegion> regions=null){
            if(texts==null||texts.Count==0||texts.Count>500||texts.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("没有可翻译的文字，试试缩小选区。");
            source=texts.ToArray();answers=new string[source.Length];
            Provider=provider;Target=Translation.TargetLanguage(target);
            if(provider=="offline"&&Target=="zh"&&regions!=null&&regions.Count==source.Length)
                PrepareOfflineHeadlines(regions);
        }
        // Keep original pixels and transcript for an English dateline. A date
        // embedded in prose must still go through the regular translator.
        static bool Dateline(string value){
            if(value.Length>110)return false;
            var match=Regex.Match(value,@"^([A-Z][a-z]{2,8} \d{1,2}, \d{4})(?:\s*[.·•|–—-]\s*(?:[Bb]y )?[A-Z][\p{L}'’-]+(?: [A-Z][\p{L}'’-]+){0,4})?$");
            DateTime date;
            return match.Success&&DateTime.TryParseExact(match.Groups[1].Value,
                new[]{"MMM d, yyyy","MMMM d, yyyy"},CultureInfo.InvariantCulture,DateTimeStyles.None,out date);
        }
        // Only normalize model input for a headline with adjacent smaller
        // type in the same column. Don't alter the OCR text, commands or IDs.
        void PrepareOfflineHeadlines(IList<TranslationRegion> regions){
            for(int i=0;i<source.Length;i++){
                var title=regions[i];
                if(title.Lines<2||title.Lines>5||title.Box.IsEmpty||source[i].Length>180)continue;
                var words=Regex.Replace(source[i],@"\s+"," ").Trim();
                if(!Regex.IsMatch(words,@"^[A-Z][A-Za-z0-9 '’,-]+[A-Za-z0-9]$")||words.Count(c=>c==' ')<4)continue;
                double height=title.Box.Height/title.Lines;
                for(int n=Math.Max(0,i-1);n<=Math.Min(i+1,source.Length-1);n++){
                    var label=regions[n];
                    if(label.Lines!=1||label.Box.IsEmpty||label.Box.Height<=0||label.Box.Height>height*.8||
                        label.Box.Left>=title.Box.Right||label.Box.Right<=title.Box.Left)continue;
                    double gap=n<i?title.Box.Top-label.Box.Bottom:label.Box.Top-title.Box.Bottom;
                    if(gap<0||gap>height*2)continue;
                    if(n<i&&Regex.IsMatch(source[n],"^[A-Z]{6,24}$"))
                        source[n]=source[n][0]+source[n].Substring(1).ToLowerInvariant();
                    else if(n>i&&Dateline(label.Text.Trim()))answers[n]=label.Text;
                    else continue;
                    source[i]=words+".";
                    suppliedPeriods.Add(i);
                }
            }
        }
        internal async Task<string[]> Run(
            Func<IList<string>,CancellationToken,string,string,Task<string[]>> send,
            Action changed,CancellationToken cancel) {
            // The offline model loads once per request. Keep its batch intact.
            int size=Provider=="offline"?500:32;
            while(Completed<Count){
                cancel.ThrowIfCancellationRequested();
                var indices=Enumerable.Range(0,Count).Where(i=>answers[i]==null).Take(size).ToArray();
                var input=indices.Select(i=>source[i]).ToArray();
                var values=await send(input,cancel,Target,Provider);
                cancel.ThrowIfCancellationRequested();
                if(values==null||values.Length!=indices.Length||values.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidOperationException("译文不完整，请重试。");
                bool echo=false;
                for(int i=0;i<indices.Length;i++){
                    if(Target=="zh" && Translation.IsUntranslatedEnglishPhrase(input[i],values[i])){
                        echo=true;continue;
                    }
                    string value=values[i];
                    if(suppliedPeriods.Contains(indices[i])&&value.Length>1&&
                       (value.EndsWith(".",StringComparison.Ordinal)||value.EndsWith("。",StringComparison.Ordinal))&&
                       value.Any(c=>c>='\u3400'&&c<='\u9fff'))
                        value=value.Substring(0,value.Length-1).TrimEnd();
                    answers[indices[i]]=value;
                }
                if(changed!=null)changed();
                if(echo)throw new InvalidOperationException("翻译服务返回了原文，请重试或切换目标语言。");
            }
            cancel.ThrowIfCancellationRequested();
            return (string[])answers.Clone();
        }
    }
}
