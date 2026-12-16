using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QingJie {
    public sealed partial class CaptureWindow {
        string imageTranslationNotice;
        string[] captureTranslatedText;
        string capturePreview;
        internal static string FirstTranslatedLine(IList<TranslationRegion> regions,IList<string> values){
            if(values==null||regions==null||values.Count!=regions.Count)return null;
            string first=null;
            for(int i=0;i<values.Count;i++){
                string text=values[i];if(string.IsNullOrWhiteSpace(text))continue;
                if(first==null)first=text;
                if(regions[i]!=null&&!string.Equals(regions[i].Text,text,StringComparison.Ordinal)){first=text;break;}
            }
            if(first==null)return null;
            string line=first.Trim();int cut=line.IndexOfAny(new[]{'\r','\n'});
            if(cut>=0)line=line.Substring(0,cut);
            if(line.Length>52){int n=char.IsHighSurrogate(line[51])?51:52;line=line.Substring(0,n)+"…";}
            return line;
        }
        void UpdateTranslationButton(string hint){
            if(translateButton==null)return;
            translateButton.ToolTip=hint;
            string caption=translationCancel!=null?"取消":surface.ShowTranslation?"原图":
                surface.TranslationImage!=null?"译图":captureTranslatedText!=null?"重排":
                hint=="重新翻译选区"?"重试":"翻译";
            translateButton.SetValue(ActionTitleProperty,caption);
            System.Windows.Automation.AutomationProperties.SetName(translateButton,hint);
            Ui.SetActive(translateButton,translationCancel!=null||surface.ShowTranslation);
        }
        internal Func<IList<string>,CancellationToken,string,string,Task<string[]>> TranslateCaptureText=Translation.TranslateImage;
        readonly DispatcherTimer captureClock=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        readonly Stopwatch captureElapsed=new Stopwatch();
        Run timeLabel;
        CaptureTranslationJob translationJob;
        CapturePhase phase;

        void ClearProgress(){
            captureClock.Stop();
            captureElapsed.Reset();
            timeLabel=null;
        }
        void ResetTranslation(){
            var active=translationCancel;
            translationCancel=null;
            if(active!=null)active.Cancel();
            ClearProgress();
            translationJob=null;
            capturePreview=null;
            captureTranslatedText=null;
            imageTranslationResult=null;
            imageTranslationPage=null;
            imageTranslationSource=null;
            imageTranslationProvider=null;
            imageTranslationTarget=null;
            imageTranslationNotice=null;
            surface.ClearTranslation();
            translationStatus.Text="";
            translationStatus.Visibility=Visibility.Collapsed;
            UpdateTranslationButton("翻译选区");
        }
        bool resumeTranslation;
        void PauseForDelivery(){
            var active=translationCancel;
            resumeTranslation=active!=null;
            if(active==null)return;
            translationCancel=null;
            active.Cancel();
            ClearProgress();
            UpdateTranslationButton("重新翻译选区");
        }
        void RestoreAfterDelivery(){
            bool resume=resumeTranslation;
            resumeTranslation=false;
            if(!CanEditCapture)return;
            if(resume){TranslateInPlace();return;}
            if(captureTranslatedText==null)return;
            string message=translationStatus.Text;
            ImageTranslationStatus();
            if(!string.IsNullOrEmpty(message)){
                translationStatus.Inlines.Add(new LineBreak());
                translationStatus.Inlines.Add(new Run(message));
                ShowStatus();
            }
        }
        string captureProvider;
        string SelectedProvider {get{return captureProvider??LocalTranslation.ForCapture(Translation.Provider);}}
        static string ProviderTitle(string key){
            return key=="local"?"本机多语翻译":key=="offline"?"离线翻译":key=="google"?"Google 翻译":"腾讯翻译";
        }
        void UseCaptureProvider(string key){
            if(!CanEditCapture||SelectedProvider==key)return;
            bool run=translationCancel!=null||translationJob!=null||captureTranslatedText!=null;
            ResetTranslation();
            captureProvider=key;
            surface.InvalidateVisual();
            if(run)TranslateInPlace();
        }
        void RefreshProvider(){
            captureProvider=null;
            if(!CanEditCapture)return;
            ResetTranslation();
            surface.InvalidateVisual();
        }
        void ChangeCaptureTarget(string language){
            if(!CanEditCapture||translationTarget==language)return;
            translationTarget=Translation.TargetLanguage(language);
            if(translationCancel!=null&&phase==CapturePhase.Reading)return;
            bool restart=translationCancel!=null||imageTranslationResult!=null||captureTranslatedText!=null||translationJob!=null;
            ResetTranslation();
            surface.InvalidateVisual();
            if(restart)TranslateInPlace();
        }
        string TargetTitle {get{return translationTarget=="zh"?"中文":"英文";}}
        void StartClock(){
            captureElapsed.Restart();
            captureClock.Tick-=UpdateClock;
            captureClock.Tick+=UpdateClock;
            captureClock.Start();
        }
        void UpdateClock(object sender,EventArgs e){
            if(timeLabel==null||closed||translationCancel==null||collecting)return;
            var seconds=(int)captureElapsed.Elapsed.TotalSeconds;
            timeLabel.Text=seconds>0?"  "+seconds+" 秒":"";
            // Reflow only when the number of digits changes.
            if(seconds==1||seconds==10||seconds==100)PositionTools();
        }
        void AddAction(string label,Action click){
            if(translationStatus.Inlines.Count>0)translationStatus.Inlines.Add(new Run("    "));
            TranslationLink(label,click);
        }
        void ShowStatus(){
            translationStatus.Visibility=Visibility.Visible;
            PositionTools();
        }
        bool CanUseOriginal {get{return captureFeatures.Ocr&&recognizedPage!=null&&recognizedSelection==surface.Selection&&!string.IsNullOrWhiteSpace(recognizedPage.Text);}}
        void CopyOriginal(){
            if(CanUseOriginal)Clipboard.SetText(recognizedPage.Text);
        }
        void ShowStage(CapturePhase next){
            phase=next;
            if(closed||collecting||translationCancel==null)return;
            string message=next==CapturePhase.Reading?"正在本机识别文字":
                next==CapturePhase.Preparing?"正在整理段落":
                ProviderTitle(SelectedProvider)+"  ·  正在译成"+TargetTitle;
            if(next==CapturePhase.Translating&&translationJob!=null&&translationJob.Count>32)
                message+="  "+translationJob.Completed+" / "+translationJob.Count;
            translationStatus.Inlines.Clear();
            if(translationJob!=null&&translationJob.Preview!=null){
                var preview=translationJob.Preview;
                translationStatus.Inlines.Add(new Run(preview.Length>48?preview.Substring(0,char.IsHighSurrogate(preview[47])?47:48)+"…":preview));
                translationStatus.Inlines.Add(new LineBreak());
            }
            translationStatus.Inlines.Add(new Run(message){FontWeight=FontWeights.SemiBold});
            timeLabel=new Run();
            translationStatus.Inlines.Add(timeLabel);
            UpdateClock(null,EventArgs.Empty);
            if(CanUseOriginal)AddAction("复制原文",CopyOriginal);
            AddAction("取消",CancelTranslation);
            ShowStatus();
        }
        void CancelTranslation(){
            if(translationCancel==null||!CanEditCapture)return;
            ResetTranslation();
            surface.InvalidateVisual();
            translationStatus.Inlines.Add(new Run("已取消翻译"));
            AddAction("重新翻译",TranslateInPlace);
            if(CanUseOriginal)AddAction("复制原文",CopyOriginal);
            ShowStatus();
        }
        void TranslationFailure(string message){
            timeLabel=null;
            translationStatus.Inlines.Clear();
            translationStatus.Inlines.Add(new Run(message));
            if(translationJob!=null&&translationJob.Completed>0&&translationJob.Completed<translationJob.Count)
                translationStatus.Inlines.Add(new Run("  已保留 "+translationJob.Completed+" 段"));
            translationStatus.Inlines.Add(new LineBreak());
            TranslationLink("重试",TranslateInPlace);
            if(CanUseOriginal){
                AddAction("复制原文",CopyOriginal);
                AddAction("查看原文",()=>ReadText(false));
            }
            if(translationJob!=null){
                if(LocalTranslation.Bundled&&SelectedProvider!="local")
                    AddAction("本机多语翻译",()=>UseCaptureProvider("local"));
                if(SelectedProvider!="offline"&&OfflinePacks.Installed!=null)
                    AddAction("中英离线翻译",()=>UseCaptureProvider("offline"));
            }
            AddAction("改译"+(translationTarget=="zh"?"英文":"中文"),()=>{ChangeCaptureTarget(translationTarget=="zh"?"en":"zh");if(translationCancel==null&&surface.TranslationImage==null)TranslateInPlace();});
            ShowStatus();
        }
        void TranslationStatus(string text){
            string message=OcrService.WithNotice(text,imageTranslationNotice);
            if(string.IsNullOrEmpty(message)&&translationStatus.Visibility==Visibility.Collapsed)return;
            translationStatus.Text=message;translationStatus.Visibility=string.IsNullOrEmpty(message)?Visibility.Collapsed:Visibility.Visible;PositionTools();
        }
        void TranslationLink(string label,Action click){
            var link=new Hyperlink(new Run(label)){Cursor=Cursors.Hand,Foreground=Ui.Tone("Accent")};if(Application.Current!=null&&Application.Current.TryFindResource("Accent")!=null)link.SetResourceReference(TextElement.ForegroundProperty,"Accent");
            link.TextDecorations=null;
            link.FontWeight=FontWeights.SemiBold;
            link.MouseEnter+=(s,e)=>link.TextDecorations=TextDecorations.Underline;
            link.MouseLeave+=(s,e)=>link.TextDecorations=null;
            link.Click+=(s,e)=>{e.Handled=true;Guard(click);};translationStatus.Inlines.Add(link);
        }
        void ImageTranslationStatus(){
            if(captureTranslatedText==null)return;
            timeLabel=null;
            translationStatus.Inlines.Clear();
            var result=imageTranslationResult;
            if(result==null){
                if(capturePreview!=null)translationStatus.Inlines.Add(new Run(capturePreview));
                translationStatus.Inlines.Add(new LineBreak());
                TranslationLink("复制译文",CopyTranslated);
                if(string.IsNullOrWhiteSpace(imageTranslationNotice)&&translationCancel!=null){
                    translationStatus.Inlines.Add(new Run("    正在排版"));
                    timeLabel=new Run();
                    translationStatus.Inlines.Add(timeLabel);
                    AddAction("取消",CancelTranslation);
                }else if(!string.IsNullOrEmpty(imageTranslationNotice))AddAction("重排",TranslateInPlace);
            }else{
                if(surface.ShowTranslation&&result.UnplacedCount==1&&captureTranslatedText.Length==1&&capturePreview!=null){
                    translationStatus.Inlines.Add(new Run(capturePreview));
                    translationStatus.Inlines.Add(new LineBreak());
                }
                if(result.UnplacedCount>0)translationStatus.Inlines.Add(new Run(result.UnplacedCount+" 处保留原文    "));
                TranslationLink(surface.ShowTranslation?"对照原图":"查看译图",TranslateInPlace);
                AddAction("查看完整译文",ViewFullTranslation);
                AddAction("复制译文",CopyTranslated);
            }
            if(CanUseOriginal)AddAction("复制原文",CopyOriginal);
            if(!string.IsNullOrEmpty(imageTranslationNotice))translationStatus.Inlines.Add(new Run(Environment.NewLine+imageTranslationNotice));
            ShowStatus();
        }
        void CopyTranslated(){
            if(captureTranslatedText!=null)Clipboard.SetText(imageTranslationResult==null?string.Join("\n\n",captureTranslatedText):imageTranslationResult.Transcript);
        }
        void ViewFullTranslation(){
            if(!CanEditCapture||!captureFeatures.Translation)return;
            if(imageTranslationResult==null||imageTranslationPage==null||imageTranslationSource==null||imageTranslationTarget!=translationTarget||imageTranslationProvider!=SelectedProvider)return;
            // Transfer the completed image/result into an independent window.
            var source=imageTranslationSource;var page=imageTranslationPage;var translated=imageTranslationResult;string target=imageTranslationTarget,provider=imageTranslationProvider;
            Guard(()=>OpenCaptureTextViewer(new TextWindow(source,target,page,translated,provider,allowTranslation:captureFeatures.Translation,allowPin:captureFeatures.Pin,captureProvider:SelectedProvider)));
        }
        bool Current(CancellationTokenSource request,Rect area,string provider){
            return !closed&&translationCancel==request&&!request.IsCancellationRequested&&
                   surface.Selection==area&&SelectedProvider==provider;
        }
        // Every asynchronous boundary has a single owner, including the
        // dispatcher tick before exporting pixels. Never write to a new crop.
        async void TranslateInPlace(){
            if(!CanEditCapture||!captureFeatures.Translation)return;
            if(translationCancel!=null){CancelTranslation();return;}
            if(surface.TranslationImage!=null){
                surface.ShowTranslation=!surface.ShowTranslation;
                UpdateTranslationButton(surface.ShowTranslation?"查看原图":"查看译图");
                surface.InvalidateVisual();
                ImageTranslationStatus();
                return;
            }
            var request=new CancellationTokenSource();
            var area=surface.Selection;
            string provider=SelectedProvider;
            translationCancel=request;
            UpdateTranslationButton("正在翻译 · 点击取消");
            StartClock();
            try{
                imageTranslationNotice=null;
                ShowStage(CapturePhase.Reading);
                // Allow the first feedback frame before expensive pixel work.
                await Dispatcher.Yield(DispatcherPriority.Background);
                if(!Current(request,area,provider))return;
                CommitText();
                var crop=surface.Export(false,false);
                var page=recognizedSelection==area?recognizedPage:null;
                if(page==null){
                    page=await CaptureDeadline.Run(t=>ReadCaptureOcr(crop,t),request.Token,90000);
                    if(!Current(request,area,provider))return;
                    if(page!=null&&page.Words.Count>0){
                        recognizedSelection=area;
                        recognizedPage=page;
                    }
                }
                if(page==null||page.Words.Count==0){TranslationFailure("没有识别到文字，请框选清晰的文字区域。");return;}
                var target=translationTarget;
                ShowStage(CapturePhase.Preparing);
                var regions=ImageTranslation.Regions(page);
                if(regions.Count==0){TranslationFailure("没有可翻译的段落，请调整选区。");return;}
                if(captureTranslatedText==null){
                    var values=ImageTranslation.TranslateWholeLabel(page,regions,target,provider);
                    if(values==null){
                        if(translationJob==null||translationJob.Target!=target||translationJob.Provider!=provider){
                            var input=await CaptureDeadline.Run(t=>OcrTranslationInput.PrepareImageAsync(crop,page,regions,t),request.Token,12000);
                            if(!Current(request,area,provider))return;
                            translationJob=new CaptureTranslationJob(input,target,provider,regions);
                        }
                        var job=translationJob;
                        ShowStage(CapturePhase.Translating);
                        int timeout=provider=="offline"||provider=="local"?120000:Math.Min(90000,22000+1000*job.Count);
                        values=await CaptureDeadline.Run(t=>job.Run(TranslateCaptureText,()=>{
                            if(Current(request,area,provider)&&job.Completed<job.Count)ShowStage(CapturePhase.Translating);
                        },t),request.Token,timeout);
                    }
                    if(!Current(request,area,provider))return;
                    captureTranslatedText=values;
                    capturePreview=FirstTranslatedLine(regions,values);
                }
                phase=CapturePhase.Composing;
                ImageTranslationStatus();
                var rendered=await CaptureDeadline.Run(t=>RenderCaptureTranslation(crop,regions,captureTranslatedText,t),request.Token,12000);
                if(!Current(request,area,provider))return;
                if(rendered==null||rendered.Image==null)throw new InvalidOperationException("未生成译图。");
                imageTranslationResult=rendered;
                imageTranslationPage=page;
                imageTranslationSource=crop;
                imageTranslationTarget=target;
                imageTranslationProvider=provider;
                imageTranslationNotice=page.Notice;
                surface.TranslationImage=rendered.Image;
                surface.TranslationBounds=area;
                surface.ShowTranslation=true;
                surface.InvalidateVisual();
                ImageTranslationStatus();
            }catch(Exception error){
                if(!Current(request,area,provider))return;
                bool timeout=error is TimeoutException||error is OperationCanceledException;
                if(captureTranslatedText!=null){
                    imageTranslationNotice=timeout?"图片排版超时，译文已保留。":"图片排版未完成，译文已保留。";
                    ImageTranslationStatus();
                }else{
                    string message=phase==CapturePhase.Reading?"本机文字识别":phase==CapturePhase.Preparing?"段落整理":ProviderTitle(SelectedProvider);
                    TranslationFailure(message+(timeout?"超时，截图已保留。":"未完成。"+error.Message));
                }
            }finally{
                if(translationCancel==request){
                    translationCancel=null;
                    ClearProgress();
                    if(!closed){
                        string hint=surface.ShowTranslation?"查看原图":captureTranslatedText!=null?"重试图片排版，不重新翻译":"重新翻译选区";
                        UpdateTranslationButton(hint);
                    }
                }
                request.Dispose();
            }
        }
    }
}
