#if TRANSLATION_CONTEXT_TESTS
// Isolated deterministic tests of production Translation.cs and
// TranslationCache.cs. No application, windows, network, images or models.
// Run only through tests/run-translation-context.ps1; normal capture builds
// must not include the dependency adapters below.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using QingJie;

internal static class TranslationContextTests {
    static int checks;
    static void Check(bool condition,string message){checks++;if(!condition)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);}
    static string[] Terms(string[] source,string[] translated){return Translation.DeviceTerms(source,translated);}
    static void Unchanged(string[] source,string[] translated,string message){Check(Terms(source,translated).SequenceEqual(translated),message);}
    static string Response(string[] values){return string.Join("\n\n",values.Select((value,i)=>"[[["+i.ToString("D4")+"]]]\n"+value));}
    static string[] Core(string[] source,string[] translated,Func<string,string,CancellationToken,Task<string>> retry,string target="zh",CancellationToken cancel=default(CancellationToken)){
        return Translation.TranslateImageCore(source,cancel,(request,language,token)=>Task.FromResult(request.Select(value=>translated[Array.IndexOf(source,value)]).ToArray()),target,retry).GetAwaiter().GetResult();
    }
    static Task<string> Failed(Exception error){var result=new TaskCompletionSource<string>();result.SetException(error);return result.Task;}
    static void RetryTests(){
        Check(Translation.CreateImageEchoRetry("tencent","zh")!=null&&Translation.CreateImageEchoRetry("google","zh")==null&&Translation.CreateImageEchoRetry("offline","zh")==null&&Translation.CreateImageEchoRetry("tencent","en")==null,"production retry factory is Tencent-to-Chinese only without switching or repeating unsupported providers");
        foreach(var phrase in new[]{"Choose your path","Please don't move.","Please don\u2019t move.","This is your view."})Check(Translation.IsUntranslatedEnglishPhrase(phrase,phrase),"English retry candidate includes grammar and contractions: "+phrase);
        Check(Translation.IsUntranslatedEnglishPhrase("Choose your path."," choose YOUR path! "),"only whitespace case and terminal punctuation differences still count as untranslated");
        foreach(var phrase in new[]{"Follow","Orbit","Nook","New York","OpenAI ChatGPT","Bonjour le monde","Elige tu camino","Choisissez votre chemin","Please visit caf\u00e9","\u8bf7\u9009\u62e9\u8def\u5f84","\uc81c\ud488 \uc0ac\uc6a9","https://example.com/the/path","C:\\the\\path.png","C:/your/path.png","./the/file.png","your picture.png","your.name@example.com","www.example.com/the/path"})Check(!Translation.IsUntranslatedEnglishPhrase(phrase,phrase),"single labels names non-English scripts accented Latin URLs email and file paths are not forced to English: "+phrase);
        Check(!Translation.IsUntranslatedEnglishPhrase("Choose your path","\u9009\u62e9\u4f60\u7684\u8def\u5f84")&&!Translation.IsUntranslatedEnglishPhrase("Choose your path",""),"already translated or blank results are not classified as echoed English");
        int calls=0,active=0,peak=0;var gate=new object();var languages=new System.Collections.Generic.List<string>();var queries=new System.Collections.Generic.List<string>();
        var source=new[]{"Choose your path","Please open your camera","This is your frame","Follow","Keep this file"};
        var originalSource=(string[])source.Clone();
        var initial=new[]{source[0],source[1],source[2],source[3],"\u4fdd\u7559\u6b64\u6587\u4ef6"};
        // Hold the first request until the second has actually entered. A short
        // delay can finish before the second request starts on an emulated CPU.
        var bothEntered=new TaskCompletionSource<bool>();
        var result=Core(source,initial,async(text,language,token)=>{lock(gate){calls++;active++;peak=Math.Max(peak,active);languages.Add(language);queries.Add(text);if(calls==2)bothEntered.TrySetResult(true);}try{using(token.Register(()=>bothEntered.TrySetCanceled()))await bothEntered.Task;return text==source[0]+"."?"\u9009\u62e9\u4f60\u7684\u8def\u5f84":"\u8bf7\u6253\u5f00\u76f8\u673a";}finally{lock(gate)active--;}});
        Check(calls==2&&peak==2&&languages.All(language=>language=="en"),"real image-core retry route is capped at two concurrent forced-English requests (calls="+calls+", peak="+peak+")");
        Check(queries.SequenceEqual(new[]{source[0]+".",source[1]+"."}),"only the provider retry payload gains a terminal period for echoed unpunctuated phrases");
        Check(result.SequenceEqual(new[]{"\u9009\u62e9\u4f60\u7684\u8def\u5f84","\u8bf7\u6253\u5f00\u76f8\u673a",source[2],"Follow","\u4fdd\u7559\u6b64\u6587\u4ef6"}),"only bounded failed phrases change; success single labels ordering and excess failures survive");
        Check(initial.SequenceEqual(new[]{source[0],source[1],source[2],source[3],"\u4fdd\u7559\u6b64\u6587\u4ef6"}),"retry never mutates first-pass response storage");
        Check(source.SequenceEqual(originalSource),"provider payload normalization never changes original source or OCR region strings");
        foreach(var phrase in new[]{"Please don't move","Please don\u2019t move","Please don't move.","Please don't move!","Please don't move?"}){
            string payload=null;var normalized=Core(new[]{phrase},new[]{phrase},(text,language,token)=>{payload=text;return Task.FromResult("\u8bf7\u4e0d\u8981\u79fb\u52a8\u3002");});
            string expected=phrase.EndsWith(".",StringComparison.Ordinal)||phrase.EndsWith("!",StringComparison.Ordinal)||phrase.EndsWith("?",StringComparison.Ordinal)?phrase:phrase+".";
            Check(payload==expected&&normalized[0]=="\u8bf7\u4e0d\u8981\u79fb\u52a8\u3002","retry payload preserves contractions and any existing sentence punctuation: "+phrase);
        }
        string trimmedPayload=null;Core(new[]{"Choose your path  "},new[]{"Choose your path"},(text,language,token)=>{trimmedPayload=text;return Task.FromResult("\u9009\u62e9\u8def\u5f84\u3002");});
        Check(trimmedPayload=="Choose your path.","terminal punctuation is added after trimming only the provider payload trailing whitespace");
        calls=0;var english=Core(new[]{"Choose your path"},new[]{"Choose your path"},(text,language,token)=>{calls++;return Task.FromResult("\u4e0d\u5e94\u4f7f\u7528");},"en");
        Check(calls==0&&english[0]=="Choose your path","English target never enters Chinese echo retry");
        foreach(var retryValue in new[]{"Choose your path",""," ","[[[0000]]]\n\u9009\u62e9\u8def\u5f84",new string('\u4e2d',257)}){
            calls=0;var unchanged=Core(new[]{"Choose your path"},new[]{"Choose your path"},(text,language,token)=>{calls++;return Task.FromResult(retryValue);});
            Check(calls==1&&unchanged[0]=="Choose your path","echo empty marker-contaminated or excessive retry is not accepted: "+retryValue.Length);
        }
        foreach(var error in new Exception[]{new InvalidOperationException("provider unavailable"),new System.Net.Http.HttpRequestException("network failed"),new OperationCanceledException("retry deadline")}){
            var partial=Core(new[]{"Choose your path","Please keep your file"},new[]{"Choose your path","Please keep your file"},(text,language,token)=>text.StartsWith("Choose",StringComparison.Ordinal)?Failed(error):Task.FromResult("\u8bf7\u4fdd\u7559\u6587\u4ef6"));
            Check(partial.SequenceEqual(new[]{"Choose your path","\u8bf7\u4fdd\u7559\u6587\u4ef6"}),"recoverable retry failure preserves first pass and independent retry success: "+error.GetType().Name);
        }
        using(var stop=new CancellationTokenSource()){
            bool cancelled=false;try{Core(new[]{"Choose your path"},new[]{"Choose your path"},(text,language,token)=>{stop.Cancel();token.ThrowIfCancellationRequested();return Task.FromResult("\u9009\u62e9");},"zh",stop.Token);}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"caller cancellation escapes retry rather than reporting stale success");
        }
        var elapsed=System.Diagnostics.Stopwatch.StartNew();var tokens=new System.Collections.Generic.List<CancellationToken>();
        var timeout=Core(new[]{"Choose your path","Please keep your file"},new[]{"Choose your path","Please keep your file"},async(text,language,token)=>{lock(tokens)tokens.Add(token);await Task.Delay(Timeout.Infinite,token);return "\u4e0d\u53ef\u5230\u8fbe";});
        Check(tokens.Count==2&&tokens[0]==tokens[1]&&tokens[0].IsCancellationRequested,"both retry requests share one actual cancellable four-second deadline");
        Check(elapsed.Elapsed.TotalSeconds<6&&timeout.SequenceEqual(new[]{"Choose your path","Please keep your file"}),"total retry timeout is one budget rather than two sequential waits and keeps echoed originals");
        calls=0;var withNoRetry=Core(new[]{"Nook","Choose your path"},new[]{"Nook","\u9009\u62e9\u8def\u5f84"},(text,language,token)=>{calls++;return Task.FromResult("\u9519\u8bef");});
        Check(calls==0&&withNoRetry.SequenceEqual(new[]{"Nook","\u9009\u62e9\u8def\u5f84"}),"successful ordinary translations add no retry request");
        Check(!Translation.CanCacheImageTranslation(new[]{"Choose your path"},new[]{"Choose your path"},"zh"),"an unresolved echoed English phrase cannot block immediate retry through the image cache");
        Check(!Translation.CanCacheImageTranslation(new[]{"Choose your path","Please keep your file"},new[]{"\u9009\u62e9\u8def\u5f84","Please keep your file"},"zh"),"a partially successful image with one unresolved echo is not cached as complete");
        Check(Translation.CanCacheImageTranslation(new[]{"Nook","Choose your path"},new[]{"Nook","\u9009\u62e9\u8def\u5f84"},"zh"),"complete translations and intentionally unchanged one-word names remain cacheable");
        Check(Translation.CanCacheImageTranslation(new[]{"Choose your path"},new[]{"Choose your path"},"en"),"English output deliberately equal to English source remains cacheable");
        Check(!Translation.CanCacheImageTranslation(new[]{"Choose your path"},new string[0],"zh")&&!Translation.CanCacheImageTranslation(new[]{"Choose your path"},new[]{""},"zh"),"incomplete or blank image responses are never cache-eligible");
    }
    static void MainTests(){
        ExactCommandTests();
        var source=new[]{"Made for your next shot.","Independent\nframing.","Choose your path.","Stay with the action.","Fold for the\nnext shoot.","Follow","Parallel","Orbit","Your height.\nYour shot.","Manual height adjustment","Independent\nwheel travel."};
        var output=new[]{"为你的下一个镜头做准备。","独立\n框定。","选择路径。","继续行动。","盖牌\n下一次射击。","遵循","平行","轨道","你的身高。\n该你了。","手动高度调节","独立轮行程。"};
        var result=Terms(source,output);
        Check(result.Length==source.Length,"card context keeps exact result count");
        Check(result[4]=="折叠\n下一次拍摄。","multiple independent card clues fix Fold and shoot without rewriting the advertisement");
        Check(result[1]=="独立\n构图。","photography framing correction is tied to its own source term");
        Check(result[5]=="跟随"&&result[6]=="平行"&&result[7]=="环绕","standalone camera-motion labels get domain-specific meanings");
        Check(result[8]=="你的身高。\n你的镜头。","multiple photography clues correct a standalone your-shot game sense without replacing its other line");
        Check(result[0]==output[0]&&result[3]==output[3]&&result[10]==output[10],"unrelated advertising wording and wheel translation are not replaced by canned copy");
        Check(output[4]=="盖牌\n下一次射击。","term policy does not mutate provider array");
        Check(Terms(new[]{"gimbal camera mast body Fold next shoot"},new[]{"万向节 桅杆 身体 弃牌 下一次射击"})[0]=="云台 立柱 机身 折叠 下一次拍摄","legacy explicit camera context retains all original device terms");
        Check(Terms(new[]{"A camera", "Fold"},new[]{"相机","盖牌"})[1]=="折叠","new Fold spelling also corrected in old camera context");
        Check(Terms(new[]{"framing", "next shot", "wheel\ntravel", "Fold"},new[]{"构图","下个镜头","车轮行程","弃牌"})[3]=="折叠","independent motion clue can span recognized source lines");
        Unchanged(new[]{"one shot", "Fold"},new[]{"一次机会","盖牌"},"single shot does not activate photography glossary");
        Unchanged(new[]{"framing", "Fold"},new[]{"框定","弃牌"},"framing without other independent clues does not activate glossary");
        Unchanged(new[]{"framing", "shot", "Fold"},new[]{"框定","镜头","盖牌"},"framing and shot without mechanism remain ambiguous");
        Unchanged(new[]{"height adjustment", "shot", "Fold"},new[]{"高度调节","机会","盖牌"},"height plus shot without framing remain ambiguous");
        foreach(var excluded in new[]{"poker","cards","card","bet","bets","betting","origami","gun","guns","rifle","rifles","firearm","firearms","shooting","bullet","bullets","ammunition"}){
            Unchanged(new[]{"camera framing next shot wheel travel",excluded,"Fold next shoot","Follow","Orbit"},new[]{"相机","排除领域","盖牌 下一次射击","遵循","轨道"},"explicit competing domain blocks corrections: "+excluded);
        }
        Unchanged(new[]{"Fold your poker cards."},new[]{"弃牌。"},"ordinary poker meaning remains unchanged");
        Unchanged(new[]{"Please follow the instructions for your camera.","The satellite will orbit Earth."},new[]{"请遵循相机说明。","卫星绕地球轨道运行。"},"ordinary Follow and Orbit sentences keep their legitimate meaning");
        Unchanged(new[]{"camera", "Follow"},new[]{"相机","遵循"},"a single standalone label is insufficient for a mode menu");
        Unchanged(new[]{"Follow","Parallel","Orbit"},new[]{"遵循","平行","轨道"},"mode words without camera or independent photographic mechanism stay unchanged");
        Unchanged(new[]{"hinge","Follow","Orbit"},new[]{"铰链","遵循","轨道"},"generic equipment alone cannot establish camera motion modes");
        var labels=Terms(new[]{"GIMBAL", " Follow. ", "Orbit:"},new[]{"云台","  遵循模式。 ","轨道模式！"});
        Check(labels[1]=="  跟随模式。 "&&labels[2]=="环绕模式！","mode label correction preserves whitespace punctuation and optional mode suffix");
        Unchanged(new[]{"camera", "Follow the route", "Orbit Mars"},new[]{"相机","遵循路线","火星轨道"},"non-label phrases are never rewritten as exact camera modes");
        Unchanged(new[]{"camera", "Follow","Orbit"},new[]{"相机","遵循你选择的规则","轨道数据"},"longer translated sentences are not blindly rewritten by label mapping");
        Unchanged(new[]{"camera", "Your shot."},new[]{"相机","该你了。"},"camera alone does not establish a standalone shot photography correction");
        Unchanged(new[]{"camera framing", "Your shot is next."},new[]{"相机构图","轮到你了。"},"ordinary shot sentences are not treated as a standalone photography slogan");
        Unchanged(new[]{"camera framing", "poker", "Your shot."},new[]{"相机构图","扑克","该你了。"},"competing game domain blocks the shot correction even with camera clues");
        var shot=Terms(new[]{"camera framing", "Your shot."},new[]{"相机构图"," 轮到你了！"});
        Check(shot[1]==" 你的镜头！","narrow photography shot correction preserves punctuation and whitespace");
        Unchanged(new[]{"camera framing", "Your shot."},new[]{"相机构图","这是你的机会和你的选择。"},"longer legitimate Chinese sentence is never broadly replaced by shot policy");
        foreach(var intentional in new[]{"你的机会。","你的射门。"})Unchanged(new[]{"camera framing", "Your shot."},new[]{"相机构图",intentional},"potential advertising pun or sports meaning is not silently rewritten: "+intentional);
        foreach(var domain in new[]{"game","games","sport","sports","soccer","football","basketball","hockey","golf","tennis"})Unchanged(new[]{"camera framing",domain,"Your shot."},new[]{"相机构图",domain,"该你了。"},"competing sports or game domain blocks shot-only correction: "+domain);
        var targetEnglish=Translation.TranslateImageCore(new[]{"camera gimbal Fold next shoot","Follow","Orbit"},CancellationToken.None,(request,language,token)=>Task.FromResult(new[]{"gimbal Fold shot","Follow","Orbit"}),"en").GetAwaiter().GetResult();
        Check(targetEnglish.SequenceEqual(new[]{"gimbal Fold shot","Follow","Orbit"}),"English target bypasses all Chinese device corrections in the real core pipeline");
        var targetChinese=Translation.TranslateImageCore(new[]{"camera Fold next shoot","Follow","Orbit"},CancellationToken.None,(request,language,token)=>Task.FromResult(new[]{"盖牌 下一次射击","遵循","轨道"}),"zh").GetAwaiter().GetResult();
        Check(targetChinese.SequenceEqual(new[]{"折叠 下一次拍摄","跟随","环绕"}),"Chinese target applies policy only after complete index-aligned injected response");
        var serializer=new JavaScriptSerializer();
        string oldKey="image:device-context-v2:tencent:zh:"+serializer.Serialize(source);
        string newKey=Translation.ImageCacheKey(source,"zh","tencent");
        Check(Translation.ImageCacheKey(new[]{"a:2:b"},"zh","tencent")!=Translation.ImageCacheKey(new[]{"a","2:b"},"zh","tencent")&&
              Translation.ImageCacheKey(new[]{"ab","c"},"zh","tencent")!=Translation.ImageCacheKey(new[]{"a","bc"},"zh","tencent"),
              "separate regions and a single literal never collide");
        var tricky=new[]{"Please close the window.","a \"quoted\" path\\with\nlines\tand\u0001","🖼\u2028图片","a,b","</script>"};
        var encodedRequest=serializer.DeserializeObject(Translation.RequestJson(tricky,"test\"language","en")) as System.Collections.Generic.Dictionary<string,object>;
        var payload=(System.Collections.Generic.Dictionary<string,object>)encodedRequest["source"];
        Check((string)payload["lang"]=="test\"language"&&((object[])payload["text_list"]).Cast<string>().SequenceEqual(tricky)&&
              (string)((System.Collections.Generic.Dictionary<string,object>)encodedRequest["target"])["lang"]=="en","provider payload round trips quotes, controls, emoji, separators and every region in order");
        Check(newKey.StartsWith("image:indexed-regions-v13-model-label:",StringComparison.Ordinal)&&newKey!=oldKey,"image cache identity invalidates results from before checked model labels");
        var cache=new TranslationCache();cache.Put(oldKey,output);
        Check(cache.Get(newKey)==null,"old wrong cached translation cannot satisfy the new policy key");
        cache.Put("image:indexed-regions-v11-sentence-context:tencent:zh:"+serializer.Serialize(source),output);
        Check(cache.Get(newKey)==null,"previous sentence-context results cannot bypass the new OCR evidence policy");
        cache.Put(newKey,result);Check(cache.Get(newKey).SequenceEqual(result),"new-policy result remains cacheable");
        Check(Translation.ImageCacheKey(source,"en","tencent")!=newKey&&Translation.ImageCacheKey(source,"zh","google")!=newKey,"image cache still isolates target languages and providers");
        Check(Translation.TextCacheKey("hello","zh","tencent")=="text:keep-abbreviations-v1:tencent:zh:auto:hello","selected-text cache invalidates results from before abbreviation preservation");
        TextAbbreviationTests();
        foreach(var pair in new[]{
            new[]{"I keep getting Al responses. I asked for cancellation and refund","I keep getting Al responses. I asked for cancellation and refund"},
            new[]{"Al-generated art","Al-generated art"},
            new[]{"An Al powered assistant","An Al powered assistant"},
            new[]{"Al\nchatbots","Al chatbots"},
            new[]{"Al-ASSISTED writing","Al-ASSISTED writing"}}){
            Check(Translation.ImageTranslationInput(pair[0])==pair[1],"plain string input cannot correct ambiguous spelling without OCR evidence: "+pair[0]);
        }
        foreach(var input in new[]{"Al said hello.","I asked Al for a refund.","Al's responses are helpful.","Al Gore","Al alloy","Al model","AL responses","Call Al.","AI responses","https://example.com/Al-generated","my_Al-generated","Al₂O₃"})Check(Translation.ImageTranslationInput(input)==input,"names chemistry URLs and uncertain spellings retain source: "+input);
        var ambiguousSource=new[]{"I keep getting Al responses. I asked for cancellation and refund"};
        string sent=null;int translations=0;
        var acronymResult=Translation.TranslateImageCore(ambiguousSource,CancellationToken.None,(request,language,token)=>{translations++;sent=request[0];return Task.FromResult(new[]{"这是提供方译文"});}).GetAwaiter().GetResult();
        Check(translations==1&&sent==ambiguousSource[0]&&ambiguousSource[0].Contains("Al responses")&&acronymResult[0]=="这是提供方译文","string-only image pipeline preserves ambiguous Al and provider wording without extra requests");
        Check(Translation.KeepImageAbbreviations(ambiguousSource,new[]{"我收到人工智能的回复"},"zh")[0]=="我收到人工智能的回复","abbreviation postprocessing cannot reintroduce an evidence-free Al to AI correction");
        var explicitSource=new[]{"I keep getting AI responses. I asked for cancellation and refund"};
        var abbreviationResult=Translation.TranslateImageCore(explicitSource,CancellationToken.None,(request,language,token)=>{
            Check(request.Count==1&&request[0]=="I keep getting AI responses. I asked for cancellation and refund","abbreviation keeps entire sentence and context in one provider input");
            return Task.FromResult(new[]{"我一直收到人工智能的回复。我要求取消和退款"});
        }).GetAwaiter().GetResult();
        Check(abbreviationResult[0]=="我一直收到AI的回复。我要求取消和退款","an explicit AI source preserves the abbreviation without rewriting the surrounding sentence");
        Check(Translation.ImageCacheKey(explicitSource,"zh","tencent")!=Translation.ImageCacheKey(ambiguousSource,"zh","tencent"),"corrected and uncorrected input copies cannot share a cached result");
        foreach(var pair in new[]{new[]{"UI","用户界面"},new[]{"UX","用户体验"},new[]{"API","应用程序编程接口"},new[]{"CPU","中央处理器"},new[]{"GPU","图形处理单元"},new[]{"PDF","便携式文档格式"},new[]{"USB","通用串行总线"}}){
            Check(Translation.KeepImageAbbreviations(new[]{"Use the "+pair[0]+" here."},new[]{"在这里使用"+pair[1]+"。"},"zh")[0]=="在这里使用"+pair[0]+"。","common technical abbreviation stays recognizable: "+pair[0]);
        }
        foreach(var word in new[]{"AI","UI","UX","API","CPU","GPU","PDF","USB"})Check(Translation.TranslateImageCore(new[]{word},CancellationToken.None,(request,language,token)=>{throw new Exception("Standalone abbreviation should not request translation");}).GetAwaiter().GetResult()[0]==word,"standalone abbreviation requires no provider call: "+word);
        foreach(var sourceText in new[]{"Artificial intelligence is useful.","AI means artificial intelligence.","AI 与人工智能","PAID work","ai responses","Al said hello."})Check(Translation.KeepImageAbbreviations(new[]{sourceText},new[]{"人工智能"},"zh")[0]=="人工智能","full terms names lowercase text and embedded letters are not blindly replaced: "+sourceText);
        Check(Translation.KeepImageAbbreviations(new[]{"AI and AI"},new[]{"AI和人工智能"},"zh")[0]=="AI和AI","mixed preserved and expanded repetitions retain all occurrences");
        Check(Translation.KeepImageAbbreviations(new[]{"AI"},new[]{"人工智能和人工智能"},"zh")[0]=="人工智能和人工智能","ambiguous occurrence alignment does not rewrite unrelated expanded terms");
        Check(Translation.KeepImageAbbreviations(new[]{"AI"},new[]{"artificial intelligence"},"en")[0]=="artificial intelligence","Chinese abbreviation preference does not rewrite English provider wording");
        foreach(string tag in new[]{"AI","Al","A1"})Check(Translation.KeepImageAbbreviations(new[]{tag+" model 12: keep all files."},new[]{"模型12：保留所有文件。"},"zh")[0]==tag+" 模型12：保留所有文件。","restore precisely the original label, without guessing ambiguous letters: "+tag);
        foreach(string candidateText in new[]{"模型13：保留文件。","A1 型号12：保留文件。","不需要模型12：保留文件。","模型12有12个文件。","模型12：这些是 AI 文件。"})Check(Translation.KeepImageAbbreviations(new[]{"AI model 12: keep all files."},new[]{candidateText},"zh")[0]==candidateText,"without a matching unambiguous omission, never insert letters: "+candidateText);
        RetryTests();
        SchedulingTests().GetAwaiter().GetResult();
        var lazyClient=typeof(Translation).GetField("client",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).GetValue(null);
        Check(!(bool)lazyClient.GetType().GetProperty("IsValueCreated").GetValue(lazyClient,null),"the production HTTP client was never constructed during these checks");
    }
    static void ExactCommandTests(){
        var commandSource=new[]{"Save As…","New folder","SELECT ALL","copy image"};
        var snapshot=(string[])commandSource.Clone();
        // Both real entry points must finish without setting up a provider,
        // reading user settings or requiring an earlier/cache-priming request.
        var image=Translation.TranslateImage(commandSource,CancellationToken.None,"zh","tencent");
        Check(image.IsCompleted&&image.GetAwaiter().GetResult().SequenceEqual(new[]{"另存为…","新建文件夹","全选","复制图片"}),"whole menus of known commands translate immediately, keeping order and ellipsis");
        var selection=Translation.TranslateScreenshotSelection("打开文件位置",CancellationToken.None,"en","tencent");
        Check(selection.IsCompleted&&selection.GetAwaiter().GetResult()=="Open file location","selected screenshot text also resolves a complete command directly in reverse");
        var reverse=Translation.TranslateImage(new[]{"另存为...","全部保存"},CancellationToken.None,"en","tencent");
        Check(reverse.IsCompleted&&reverse.GetAwaiter().GetResult().SequenceEqual(new[]{"Save as...","Save all"}),"reverse menu translation preserves three typed dots");
        image.Result[0]="mutated";
        Check(commandSource.SequenceEqual(snapshot)&&Translation.ExactScreenshotCommands(new[]{"Save As…"},"zh","tencent")[0]=="另存为…","caller mutation cannot alter source or dictionary values");
        foreach(string mismatch in new[]{"Select all files","Select  all","Select all.","selectAll","Select All (Ctrl+A)","C:\\copy image","Copy image.png","Copy image2","Save as Al","Open","Back","Select\nall","<Copy image>","Save\u00a0as","sAvE aS","Copy image图片","Switch on the light."})
            Check(Translation.ExactScreenshotCommands(new[]{mismatch},"zh","tencent")==null,"sentence, shortcut, identifier or uncertain OCR never becomes a command: "+mismatch);
        foreach(string provider in new[]{"offline","google","another"})Check(Translation.ExactScreenshotCommands(new[]{"New folder"},"zh",provider)==null,"alternative provider bypassed by no local command: "+provider);
        Check(Translation.StandaloneWordMeaning("Open","zh","tencent")=="打开 / 开放"&&Translation.StandaloneWordMeaning("copy","zh","tencent")=="复制 / 副本"&&Translation.StandaloneWordMeaning("Save","zh","tencent")=="保存 / 挽救","isolated dictionary entries keep the interface and ordinary senses");
        foreach(var item in new[]{"Download 下载","Upload 上传","Install 安装","Uninstall 卸载","Rename 重命名","Undo 撤销","Redo 重做","Retry 重试"}){
            string[] pair=item.Split(' ');
            Check(Translation.StandaloneWordMeaning(pair[0],"zh","tencent")==pair[1]&&Translation.StandaloneWordMeaning(pair[0].ToLowerInvariant(),"zh","tencent")==pair[1]&&Translation.StandaloneWordMeaning(pair[0]+".","zh","tencent")==null,
                "an isolated interface verb has a local gloss without rewriting prose: "+pair[0]);
        }
        foreach(var word in new[]{"Open.","OPEN"," Open","Open air","GitHub","SetTings","AI","Al"})
            Check(Translation.StandaloneWordMeaning(word,"zh","tencent")==null,"dictionary never normalizes punctuated, mixed-case or unknown words: "+word);
        Check(Translation.StandaloneWordMeaning("Save","zh","offline")==null&&Translation.StandaloneWordMeaning("Save","zh","google")==null&&Translation.StandaloneWordMeaning("Save","en","tencent")==null,"literal word lookup honors provider selection and target language");
        Check(Translation.ExactScreenshotCommands(new[]{"New folder","ordinary prose"},"zh","tencent")==null,"mixed-content screenshots stay together on their usual contextual provider");
        Check(Translation.ExactScreenshotCommands(new[]{"New folder"},"en","tencent")==null&&Translation.ExactScreenshotCommands(new[]{"新建文件夹"},"zh","tencent")==null,"source and target are not inverted or guessed");
        using(var cts=new CancellationTokenSource()){cts.Cancel();Check(Translation.TranslateImage(new[]{"New folder"},cts.Token,"zh","tencent").IsCanceled&&Translation.TranslateScreenshotSelection("New folder",cts.Token,"zh","tencent").IsCanceled,"already cancelled screenshot requests never yield local results");}
    }
    static async Task SchedulingTests(){
        // Use manually released requests, not elapsed-time assumptions or live providers.
        var inputs=new[]{"one","two","three"};int calls=0;
        var releases=inputs.Select(x=>new TaskCompletionSource<string>()).ToArray();
        var third=new TaskCompletionSource<bool>();
        var job=Translation.TranslateIndependentRegions(inputs,CancellationToken.None,(text,token)=>{
            int i=Array.IndexOf(inputs,text);Interlocked.Increment(ref calls);if(i==2)third.TrySetResult(true);return releases[i].Task;
        });
        Check(calls==2,"two Google paragraphs start without waiting for the first reply");
        releases[1].SetResult("B");if(await Task.WhenAny(third.Task,Task.Delay(2000))!=third.Task)throw new Exception("free region lane did not start next paragraph");
        releases[2].SetResult("C");releases[0].SetResult("A");
        Check((await job).SequenceEqual(new[]{"A","B","C"}),"out-of-order individual replies retain their original paragraphs");
        int distinctCalls=0;var repeated=new[]{"Open","Save","Open","open"," Open","Save"};
        var deduplicated=await Translation.TranslateIndependentRegions(repeated,CancellationToken.None,(text,token)=>{Interlocked.Increment(ref distinctCalls);return Task.FromResult("译:"+text);});
        Check(distinctCalls==4&&deduplicated.SequenceEqual(repeated.Select(x=>"译:"+x)),"identical independent labels need one request; case, leading whitespace and every output position survive");
        using(var stop=new CancellationTokenSource()){
            calls=0;var cancelled=Translation.TranslateIndependentRegions(inputs,stop.Token,async(text,token)=>{Interlocked.Increment(ref calls);await Task.Delay(Timeout.Infinite,token);return text;});
            stop.Cancel();bool observed=false;try{await cancelled;}catch(OperationCanceledException){observed=true;}
            Check(observed&&calls==2,"cancelling stops both lanes without sending queued text");
        }
        var labels=Enumerable.Range(1,85).Select(i=>"Label "+i).ToArray();int online=0,offline=0;
        var bounded=await Translation.TranslateImageCore(labels,CancellationToken.None,(batch,lang,token)=>{online++;return Task.FromResult(batch.Select(value=>"译"+value).ToArray());});
        var together=await Translation.TranslateImageCore(labels,CancellationToken.None,(batch,lang,token)=>{offline++;return Task.FromResult(batch.Select(value=>"译"+value).ToArray());},"zh",null,500);
        Check(online==3&&offline==1&&bounded.SequenceEqual(together),"85 short labels keep identical placement with one offline model job instead of three");
    }
    static void TextAbbreviationTests(){
        string source="Use the AI assistant to read the PDF.\nKeep the original file.";int calls=0;
        var result=Translation.TranslateTextCore(source,CancellationToken.None,(batch,language,token)=>{
            calls++;Check(batch.Count==1&&batch[0]==source,"selected-text translation sends the entire sentence with original paragraph breaks");
            return Task.FromResult(new[]{"使用人工智能助手阅读便携式文档格式。\n保留原始文件。"});
        }).GetAwaiter().GetResult();
        Check(calls==1&&result=="使用AI助手阅读PDF。\n保留原始文件。","selected and whole-image translation share the abbreviation preference without extra requests");
        foreach(var word in new[]{"AI","UI","UX","API","CPU","GPU","PDF","USB"}){
            var kept=Translation.TranslateTextCore(" "+word+" ",CancellationToken.None,(batch,language,token)=>{throw new Exception("Literal abbreviation must not request translation");}).GetAwaiter().GetResult();
            Check(kept==" "+word+" ","selected standalone abbreviation completes locally and keeps whitespace: "+word);
        }
        var name=Translation.TranslateTextCore("Al responses",CancellationToken.None,(batch,language,token)=>{
            Check(batch[0]=="Al responses","ordinary selected text does not apply OCR spelling guesses");return Task.FromResult(new[]{"艾尔的回复"});
        }).GetAwaiter().GetResult();
        Check(name=="艾尔的回复","a selected person's name is not converted into a technical abbreviation");
        var english=Translation.TranslateTextCore("AI",CancellationToken.None,(batch,language,token)=>{throw new Exception("No request needed");},"en").GetAwaiter().GetResult();
        Check(english=="AI","standalone English abbreviation also needs no round trip");
        foreach(var malformed in new[]{new string[0],new[]{"ok","extra"},new[]{""},null}){
            bool failed=false;try{Translation.TranslateTextCore("Please translate this",CancellationToken.None,(batch,language,token)=>Task.FromResult(malformed)).GetAwaiter().GetResult();}catch(InvalidOperationException){failed=true;}
            Check(failed,"malformed selected-text output is rejected before caching or display");
        }
        using(var stop=new CancellationTokenSource()){
            bool cancelled=false;try{Translation.TranslateTextCore("Use AI",stop.Token,(batch,language,token)=>{stop.Cancel();return Task.FromResult(new[]{"使用人工智能"});}).GetAwaiter().GetResult();}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"cancelled selected-text response cannot commit abbreviation processing or cached success");
        }
    }
    static int Main(){try{MainTests();Console.WriteLine("PASS "+checks+" isolated translation-context checks; no network, UI or models");return 0;}catch(Exception error){Console.Error.WriteLine(error);return 1;}}
}

// Compile-time adapters for dependencies not used by these tests. Every access
// that could touch app state, offline packs or another provider fails closed.
namespace QingJie {
    public sealed class RegressionSettings {public string TranslationProvider{get{throw new InvalidOperationException("Real app settings are forbidden in this runner.");}}}
    public static class AppState {public static RegressionSettings Settings{get{throw new InvalidOperationException("Real app state is forbidden in this runner.");}}}
    public static class OfflinePacks {public static string CacheIdentity{get{throw new InvalidOperationException("Offline packs are forbidden in this runner.");}}}
    public static class OfflineTranslation {public static Task<string[]> Translate(System.Collections.Generic.IList<string> texts,string target,CancellationToken token){throw new InvalidOperationException("Offline inference is forbidden in this runner.");}}
    public static class LocalTranslation {public static Task<string[]> Translate(System.Collections.Generic.IList<string> texts,string target,CancellationToken token){throw new InvalidOperationException("Local model access is forbidden in this runner.");}}
    public static class GoogleTranslation {public static Task<string> Translate(string text,string target,CancellationToken token,SemaphoreSlim slots){throw new InvalidOperationException("Google requests are forbidden in this runner.");}}
    public static class Geometry {public static bool IsHangul(char c){return c>=0xAC00&&c<=0xD7AF;}}
    public static class OcrLanguagePacks {public static bool IsScript(char c,string language){return language=="jpn"?(c>=0x3040&&c<=0x30FF):language=="rus"?(c>=0x0400&&c<=0x04FF):language=="ara"?(c>=0x0600&&c<=0x06FF):language=="tha"?(c>=0x0E00&&c<=0x0E7F):false;}}
}
#endif
