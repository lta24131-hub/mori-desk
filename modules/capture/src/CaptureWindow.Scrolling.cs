using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace QingJie {
    public sealed partial class CaptureWindow {
        ExternalScrollCaptureSession scrollingCapture;
        internal long CaptureGeneration;
        internal Action<ScrollCapturePreviewWindow> PresentScrollRecovery;
        internal Func<ExternalScrollCaptureSession,Func<ExternalScrollResult,Task<ExternalScrollExportReply>>,Func<Task<bool>>,Task<ExternalScrollResult>> RunScrollSession=(session,output,handoff)=>session.RunAsync(output,handoff);
        internal bool IsScrollingCapture {get{return scrollingCapture!=null;}}
        internal static bool AcceptCaptureWheel(bool isClosed,bool isCollecting,bool isSuspended,bool hasExternalSession){return !isClosed&&!isCollecting&&!isSuspended&&!hasExternalSession;}
        internal static System.Drawing.Rectangle ScrollRegion(Snapshot snapshot,Rect selection,double scaleX,double scaleY){
            if(snapshot==null||snapshot.Image==null||selection.IsEmpty||selection.Width<3||selection.Height<3)throw new ArgumentException("请先选择截图区域。");
            if(double.IsNaN(scaleX)||double.IsInfinity(scaleX)||scaleX<=0||double.IsNaN(scaleY)||double.IsInfinity(scaleY)||scaleY<=0)throw new ArgumentException("截图缩放比例无效，请重新截图。");
            var crop=Geometry.PixelCrop(selection,scaleX,scaleY,snapshot.Image.PixelWidth,snapshot.Image.PixelHeight);
            return new System.Drawing.Rectangle(snapshot.Bounds.X+crop.X,snapshot.Bounds.Y+crop.Y,crop.Width,crop.Height);
        }
        internal static Int32Rect ScrollingPinBounds(int width,int height,System.Drawing.Rectangle region,System.Drawing.Rectangle work,double scaleX,double scaleY){
            if(width<1||height<1||region.Width<1||region.Height<1||work.Width<1||work.Height<1)throw new ArgumentException("贴图尺寸或显示区域无效。");
            if(double.IsNaN(scaleX)||double.IsInfinity(scaleX)||scaleX<=0)scaleX=1;
            if(double.IsNaN(scaleY)||double.IsInfinity(scaleY)||scaleY<=0)scaleY=1;
            int marginX=(int)Math.Min((work.Width-1)/2,Math.Ceiling((PinFrame.Inset+12)*scaleX));
            int marginY=(int)Math.Min((work.Height-1)/2,Math.Ceiling((PinFrame.Inset+12)*scaleY));
            // A stitched image is not the original viewport. Keep its aspect
            // ratio and source anchor, but fit the whole result on that monitor.
            double scale=Math.Min(1,Math.Min(region.Width/(double)width,Math.Min((work.Width-2*marginX)/(double)width,(work.Height-2*marginY)/(double)height)));
            int w=Math.Max(1,(int)Math.Round(width*scale)),h=Math.Max(1,(int)Math.Round(height*scale));
            int x=Math.Max(work.Left+marginX,Math.Min(region.Left,work.Right-marginX-w));
            int y=Math.Max(work.Top+marginY,Math.Min(region.Top,work.Bottom-marginY-h));
            return new Int32Rect(x,y,w,h);
        }
        bool OwnsScrollingSession(ExternalScrollCaptureSession session){
            return session!=null&&!closed&&!AppState.Quitting&&scrollingCapture==session&&!session.IsDisposed;
        }
        ExternalScrollCaptureSession PrepareScrollingSession(ScrollCaptureStartupTiming timing){
            FinishShapeGesture();FinishTextGesture();CommitText();
            if(!ValidateCaptureTextBounds())return null;
            var draft=surface.Draft;
            if(draft!=null){
                if(HasDrawingContent(draft)){
                    if(draft.Kind=="mosaic")surface.PrepareMosaic(draft);
                    surface.Marks.Add(draft);RecordAnnotationAdded(draft);
                }
                surface.Draft=null;
            }
            var region=ScrollRegion(shot,surface.Selection,surface.ScaleX,surface.ScaleY);
            var marks=ExternalScrollCaptureSession.ConvertAnnotations(surface.Marks,surface.Selection,
                surface.ScaleX,surface.ScaleY,region.X-shot.Bounds.X,region.Y-shot.Bounds.Y);
            var warm=AppState.ClaimScrollWarm(this);
            try{
                return new ExternalScrollCaptureSession(AppDomain.CurrentDomain.BaseDirectory,region,shot.Bounds,
                    surface.ScaleX,marks,captureFeatures,warm,timing);
            }catch{if(warm!=null)warm.Dispose();throw;}
        }
        async void BeginScrollingCapture(){await StartScrollingCaptureAsync();}
        internal async Task StartScrollingCaptureAsync(){
            if(!captureFeatures.Scrolling||!CanEditCapture||dragging||!HasCaptureRegion||AppState.Quitting)return;
            var timing=ScrollCaptureStartupTiming.Start();
            ScrollCaptureStartupTiming.Mark(timing,ScrollCaptureStartupStage.Click);
            ExternalScrollCaptureSession session=null;
            Exception failure=null;
            try{
                session=PrepareScrollingSession(timing);
                if(session==null)return;
                scrollingCapture=session;
                ResetTranslation();
                SetScrollingPreparationUi(true);
                TranslationStatus("正在准备长截图…  准备好后在选区内向下滚动，Esc 取消");
                // The helper owns live stitching, follow-preview and editing.
                // It cannot sample until a validated handoff has hidden the mask.
                var result=await RunScrollSession(session,
                    output=>Dispatcher.InvokeAsync(()=>ExportScrollingImage(session,output)).Task.Unwrap(),
                    ()=>Dispatcher.InvokeAsync(()=>HandoffScrollingCaptureAsync(session)).Task.Unwrap());
                if(OwnsScrollingSession(session))await FinishScrollingSessionAsync(session,result);
            }catch(Exception error){failure=error;}
            try{
                if(failure!=null)await HandleScrollingFailureAsync(session,failure);
            }finally{if(session!=null)session.Dispose();}
        }
        internal async Task<bool> HandoffScrollingCaptureAsync(ExternalScrollCaptureSession session){
            if(!OwnsScrollingSession(session)||!session.CanReleaseStart)return false;
            SuspendCaptureOverlay();
            // Let the desktop compositor retire our overlay on the first frame.
            await Task.Delay(40);
            return OwnsScrollingSession(session)&&session.CanReleaseStart&&captureOverlaySuspended;
        }
        void CompleteScrollingSession(ExternalScrollCaptureSession session,ExternalScrollResult result=null){
            if(!OwnsScrollingSession(session))return;
            scrollingCapture=null;
            session.Dispose();
            if(result!=null)session.CleanupCompletedFiles(result,result.status=="ok");
            Close();
        }
        async Task FinishScrollingSessionAsync(ExternalScrollCaptureSession session,ExternalScrollResult result){
            if(result==null)throw new InvalidOperationException("长截图未返回结果。");
            if(result.status=="cancelled"){CompleteScrollingSession(session,result);return;}
            if(result.status!="ok")throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.message)?"长截图未完成。":result.message);
            // Modern helpers need an accepted local export before a final 'ok'.
            // Acknowledge that result without sending the bitmap a second time.
            if(result.exportId>0){CompleteScrollingSession(session,result);return;}
            // Older helpers terminate on output. Keep their stitched pixels in
            // an independent viewer if the destination declines or fails.
            var image=await Task.Run(()=>session.LoadImage(result),outputLifetime.Token);
            if(!OwnsScrollingSession(session))return;
            var delivery=await SubmitScrollingImageAsync(session,result.action,image);
            if(!OwnsScrollingSession(session))return;
            if(delivery.Completed){CompleteScrollingSession(session,result);return;}
            try{ShowScrollingRecovery(session,image,delivery.Retained("长截图"));}
            catch(Exception presentationError){RestoreScrollingEditor(session,presentationError);}
        }
        Int32Rect LongImageBounds(BitmapSource image){
            var region=ScrollRegion(shot,surface.Selection,surface.ScaleX,surface.ScaleY);
            var work=System.Windows.Forms.Screen.FromRectangle(region).WorkingArea;
            return ScrollingPinBounds(image.PixelWidth,image.PixelHeight,region,work,surface.ScaleX,surface.ScaleY);
        }
        Task<CaptureDelivery> SubmitScrollingImageAsync(ExternalScrollCaptureSession session,string action,BitmapSource image){
            if(!OwnsScrollingSession(session))throw new OperationCanceledException();
            if(!CaptureDelivery.Allows(action,captureFeatures))throw new InvalidOperationException("此截图功能已关闭。");
            var submit=CaptureDelivery.Destination(action,this,OutputActions,
                (pixels,token)=>OutputActions.Pin(pixels,LongImageBounds(pixels),token));
            return CaptureDelivery.SendAsync(image,submit,outputLifetime.Token);
        }
        async Task<ExternalScrollExportReply> ExportScrollingImage(ExternalScrollCaptureSession session,ExternalScrollResult output){
            if(!OwnsScrollingSession(session))return ExternalScrollExportReply.Cancelled();
            if(output==null||!CaptureDelivery.Allows(output.action,captureFeatures))
                return ExternalScrollExportReply.Failure("此截图功能已关闭，可在设置中开启后重新截图。");
            if(collecting)return ExternalScrollExportReply.Failure("正在处理上一次输出，请稍后重试。");
            collecting=true;
            try{
                var image=await Task.Run(()=>session.LoadImage(output),outputLifetime.Token);
                var delivery=await SubmitScrollingImageAsync(session,output.action,image);
                return delivery.Reply();
            }catch(OperationCanceledException){return ExternalScrollExportReply.Cancelled();}
            catch(Exception error){return ExternalScrollExportReply.Failure(error.Message);}
            finally{collecting=false;}
        }
        void ShowScrollingRecovery(ExternalScrollCaptureSession session,BitmapSource image,string notice){
            if(!OwnsScrollingSession(session))return;
            var preview=new ScrollCapturePreviewWindow(image,captureFeatures);
            try{
                preview.OutputActions=OutputActions;
                if(captureFeatures.Pin)preview.SetPinBounds(LongImageBounds(image));
                preview.SetNotice(notice);
                if(PresentScrollRecovery!=null)PresentScrollRecovery(preview);else preview.Show();
                if(!OwnsScrollingSession(session)){preview.Close();return;}
            }catch{preview.Close();throw;}
            // The presentation is now independent of the original overlay.
            CompleteScrollingSession(session);
        }
        internal async Task HandleScrollingFailureAsync(ExternalScrollCaptureSession session,Exception error){
            if(closed||AppState.Quitting||scrollingCapture!=session)return;
            var recovery=session==null?null:session.RecoverySnapshot();
            if(recovery!=null&&recovery.CompletedExportId>0){
                // Reply transport failure after a commit must never resubmit.
                CompleteScrollingSession(session);return;
            }
            if(recovery!=null&&recovery.VerifiedImage!=null){
                try{
                    var image=await Task.Run(()=>session.LoadImage(recovery.VerifiedImage),outputLifetime.Token);
                    if(!OwnsScrollingSession(session))return;
                    ShowScrollingRecovery(session,image,"滚动已中断，长截图已保留。请检查后再保存。");
                    return;
                }catch(Exception recoveryError){
                    error=new InvalidOperationException(error.Message+"  长截图恢复失败。"+recoveryError.Message,recoveryError);
                }
            }
            if(closed||AppState.Quitting||scrollingCapture!=session)return;
            RestoreScrollingEditor(session,error);
        }
        void RestoreScrollingEditor(ExternalScrollCaptureSession session,Exception error){
            if(closed||AppState.Quitting||scrollingCapture!=session)return;
            DisposeScrollingCapture();
            ResumeCaptureOverlay();SetScrollingPreparationUi(false);FocusCaptureOverlay();
            TranslationStatus("长截图未完成，原截图和标注已保留。"+error.Message);
        }
        void DisposeScrollingCapture(){
            var current=scrollingCapture;scrollingCapture=null;
            if(current!=null)current.Dispose();
        }
    }
}
