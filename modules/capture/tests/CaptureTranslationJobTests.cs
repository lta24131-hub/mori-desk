using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QingJie;

internal static class CaptureTranslationJobTests {
    internal static async Task Run(Action<bool,string> check){
        CheckLocalTranslation(check);
        await CheckDeadline(check);
        await CheckBatchRetry(check);
        await CheckEcho(check);
    }

    static void CheckLocalTranslation(Action<bool,string> check){
        check(LocalTranslation.ForCapture("offline")=="offline"&&LocalTranslation.ForCapture("google")=="google",
            "choosing the bilingual pack or Google still selects it for a capture");
        check(LocalTranslation.ForCapture("tencent")==(LocalTranslation.Bundled?"local":"tencent"),
            "only the build with a paired inventory selects multilingual inference by default");
        var source=new[]{"Example phrase"};
        check(Translation.ImageCacheKey(source,"zh","local")!=Translation.ImageCacheKey(source,"zh","tencent")&&
              Translation.ImageCacheKey(source,"zh","local")!=Translation.ImageCacheKey(source,"en","local"),
              "a web response and a different target cannot satisfy a local capture");
        var answers=LocalTranslation.Parse("{\"translations\":[\"早上好\",\"欢迎\"]}",2);
        check(answers.SequenceEqual(new[]{"早上好","欢迎"}),"local response keeps region order");
        foreach(var input in new[]{"","{}","{\"translations\":[\"缺少\"]}","{\"translations\":[\"第一行\",\" \"]}"}){
            bool failed=false;
            try{LocalTranslation.Parse(input,2);}catch(System.IO.InvalidDataException){failed=true;}
            check(failed,"reject an incomplete local response");
        }
        check(LocalTranslation.DeviceVocabulary("Bluetooth loudspeakers","Bluetooth 音频盒子")=="蓝牙音箱"&&
              LocalTranslation.DeviceVocabulary("Bluetooth adapter","Bluetooth 适配器")=="蓝牙适配器"&&
              LocalTranslation.DeviceVocabulary("Sound effects","声音盒子")=="声音盒子",
              "product terminology requires matching source words");
        check(Translation.ExactScreenshotCommand("Sign out","zh","local")=="退出登录"&&
              Translation.ExactScreenshotCommand("Sign out later","zh","local")==null,
              "account menu commands do not override sentences");
    }

    static async Task CheckDeadline(Action<bool,string> check){
        // The provider deliberately ignores cancellation. A zero budget orders
        // the deadline before the reply without depending on machine speed.
        var reply=new TaskCompletionSource<string[]>();
        var job=new CaptureTranslationJob(new[]{"First page"},"zh","tencent");
        var worker=CancellationToken.None;
        Task<string[]> obsolete=null;
        int changes=0;
        var waiting=CaptureDeadline.Run(token=>{
            worker=token;
            obsolete=job.Run((texts,t,target,provider)=>reply.Task,()=>changes++,token);
            return obsolete;
        },CancellationToken.None,0);
        bool expired=false;
        try{await waiting;}catch(TimeoutException){expired=true;}
        check(expired&&worker.IsCancellationRequested&&!reply.Task.IsCompleted&&job.Completed==0,
            "the stage deadline signals its worker and returns before a stalled provider replies");
        var result=await job.Run((texts,t,target,provider)=>Task.FromResult(new[]{"首页"}),()=>changes++,CancellationToken.None);
        reply.SetResult(new[]{"过期回复"});
        try{await obsolete;}catch(OperationCanceledException){}
        check(obsolete.IsCanceled&&job.Preview=="首页"&&result.Single()=="首页"&&changes==1,
            "a provider replying after timeout cannot overwrite the successful retry or publish progress");

        using(var owner=new CancellationTokenSource()){
            var late=new TaskCompletionSource<string>();
            var pending=CaptureDeadline.Run(t=>{worker=t;return late.Task;},owner.Token,60000);
            owner.Cancel();
            try{await pending;}catch(OperationCanceledException){}
            check(pending.IsCanceled&&worker.IsCancellationRequested&&!late.Task.IsCompleted,
                "user cancellation detaches a blocked stage immediately and is distinct from timeout");
            late.SetException(new InvalidOperationException("late failure"));
            bool started=false;
            var stopped=CaptureDeadline.Run(t=>{started=true;return Task.FromResult(1);},owner.Token,60000);
            try{await stopped;}catch(OperationCanceledException){}
            check(stopped.IsCanceled&&!started&&pending.IsCanceled,
                "a cancelled capture never starts another stage and a late provider fault cannot change its outcome");
        }
    }

    static async Task CheckBatchRetry(Action<bool,string> check){
        var input=Enumerable.Range(1,33).Select(n=>"Section "+n).ToArray();
        var expected=input.Select(s=>"译文 "+s).ToArray();
        var job=new CaptureTranslationJob(input,"zh","tencent");
        var calls=new List<string[]>();
        var progress=new List<int>();
        Action changed=()=>progress.Add(job.Completed);
        Func<IList<string>,CancellationToken,string,string,Task<string[]>> send=(texts,token,target,provider)=>{
            check(target=="zh"&&provider=="tencent","every batch keeps the original target and provider");
            calls.Add(texts.ToArray());
            if(calls.Count==2)throw new TimeoutException();
            return Task.FromResult(texts.Select(s=>"译文 "+s).ToArray());
        };
        bool failed=false;
        try{await job.Run(send,changed,CancellationToken.None);}catch(TimeoutException){failed=true;}
        check(failed&&calls.Count==2&&calls[0].SequenceEqual(input.Take(32))&&calls[1].SequenceEqual(input.Skip(32)),
            "Tencent receives the first 32 paragraphs in order and the final paragraph separately");
        check(job.Count==33&&job.Completed==32&&job.Preview==expected[0]&&progress.SequenceEqual(new[]{32}),
            "the first batch remains available for preview after the second batch fails");
        var result=await job.Run(send,changed,CancellationToken.None);
        check(calls.Count==3&&calls[2].SequenceEqual(input.Skip(32))&&result.SequenceEqual(expected)&&progress.SequenceEqual(new[]{32,33}),
            "retry sends only the missing paragraph and returns all 33 translations in source order");
        result[0]="edited";
        var again=await job.Run(send,changed,CancellationToken.None);
        check(calls.Count==3&&again.SequenceEqual(expected)&&progress.Count==2,
            "reusing a completed job never resends text or exposes its internal results for mutation");
    }

    static async Task CheckEcho(Action<bool,string> check){
        var input=new[]{"GitHub","Choose your path.","Next page"};
        var job=new CaptureTranslationJob(input,"zh","tencent");
        bool rejected=false;
        try{
            await job.Run((texts,t,target,provider)=>Task.FromResult(new[]{"GitHub",input[1],"下一页"}),null,CancellationToken.None);
        }catch(InvalidOperationException error){rejected=error.Message.Contains("原文");}
        check(rejected&&job.Completed==2&&job.Preview=="下一页",
            "an English sentence echoed on a Chinese request is rejected while a name and a valid translation survive");
        var fixedResult=await job.Run((texts,t,target,provider)=>{
            check(texts.SequenceEqual(new[]{input[1]}),"only the echoed sentence is retried");
            return Task.FromResult(new[]{"选择你的路径。"});
        },null,CancellationToken.None);
        check(fixedResult.SequenceEqual(new[]{"GitHub","选择你的路径。","下一页"}),
            "the corrected sentence fills its original slot");
        var english=new CaptureTranslationJob(input,"en","tencent");
        var unchanged=await english.Run((texts,t,target,provider)=>Task.FromResult(texts.ToArray()),null,CancellationToken.None);
        check(unchanged.SequenceEqual(input),"an English target allows already English text to remain unchanged");
    }
}
