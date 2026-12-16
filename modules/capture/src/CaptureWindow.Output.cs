using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace QingJie {
    // Per-window dependencies, not global test switches. The same transaction
    // path is exercised with synthetic outputs without touching the desktop.
    internal interface ICaptureOutputActions {
        Task<bool> Copy(BitmapSource image,CancellationToken cancel);
        Task<bool> Save(BitmapSource image,Window owner,CancellationToken cancel);
        Task<bool> Pin(BitmapSource image,Int32Rect bounds,CancellationToken cancel);
    }
    internal sealed class CaptureOutputActions : ICaptureOutputActions {
        public async Task<bool> Copy(BitmapSource image,CancellationToken cancel){await ImageFiles.CopyAsync(image,cancel);return true;}
        public Task<bool> Save(BitmapSource image,Window owner,CancellationToken cancel){return ImageFiles.SaveAsync(image,owner,cancel);}
        public async Task<bool> Pin(BitmapSource image,Int32Rect bounds,CancellationToken cancel){
            cancel.ThrowIfCancellationRequested();
            if(AppState.Pins==null)throw new InvalidOperationException("贴图服务暂不可用，请稍后重试。");
            await AppState.Pins.NewAtAsync(image,bounds,cancel);return true;
        }
    }
    // A cancelled picker keeps its source. A committed write still counts if
    // its original window was closed while the destination was finishing.
    internal sealed class CaptureDelivery {
        internal readonly bool Completed;
        internal readonly string Error;
        CaptureDelivery(bool completed,string error=null){Completed=completed;Error=error;}
        internal static bool Allows(string action,CaptureFeatures features){
            switch(action){
                case "copy":case "save":return true;
                case "pin":return features.Pin;
                case "collect":return features.Collect;
                default:return false;
            }
        }
        internal static string Pending(string action){
            switch(action){
                case "copy":return "正在复制图片…";
                case "save":return "请选择保存位置…";
                case "pin":return "正在贴到屏幕…";
                case "collect":return "正在收藏到素材库…";
                default:throw new ArgumentException("未知的截图操作。");
            }
        }
        internal static Func<BitmapSource,CancellationToken,Task<bool>> Destination(
            string action,Window owner,ICaptureOutputActions outputs,
            Func<BitmapSource,CancellationToken,Task<bool>> pin){
            switch(action){
                case "copy":return outputs.Copy;
                case "save":return (image,token)=>outputs.Save(image,owner,token);
                case "pin":return pin;
                case "collect":
                    var collect=MoriDesk.DeskRuntime.CollectImage;
                    if(collect==null)return null;
                    return (image,token)=>collect(image);
                default:throw new ArgumentException("未知的截图操作。");
            }
        }
        internal static async Task<CaptureDelivery> SendAsync(BitmapSource image,
            Func<BitmapSource,CancellationToken,Task<bool>> submit,CancellationToken token){
            try{
                token.ThrowIfCancellationRequested();
                if(image==null)throw new InvalidOperationException("图片尚未准备好。");
                if(submit==null)throw new InvalidOperationException("目标暂不可用，请更换保存方式。");
                return new CaptureDelivery(await submit(image,token));
            }catch(OperationCanceledException){return new CaptureDelivery(false);}
            catch(Exception error){return new CaptureDelivery(false,string.IsNullOrWhiteSpace(error.Message)?"请稍后重试。":error.Message);}
        }
        internal string Retained(string item){
            return Error==null?item+"已保留，可重试或选择其他保存方式。":item+"已保留。"+Error;
        }
        internal ExternalScrollExportReply Reply(){
            if(Completed)return ExternalScrollExportReply.Success();
            return Error==null?ExternalScrollExportReply.Cancelled():ExternalScrollExportReply.Failure(Error);
        }
    }
    public sealed partial class CaptureWindow {
        internal ICaptureOutputActions OutputActions=new CaptureOutputActions();
        internal Action<TextWindow> PresentTextViewer;
        internal Func<BitmapSource,CancellationToken,Task<OcrPage>> ReadCaptureOcr=OcrWorker.ReadForTranslation;
        readonly CancellationTokenSource outputLifetime=new CancellationTokenSource();
        TextWindow captureTextViewer;

        internal async Task<bool> RunCaptureOutputAsync(string pending,Func<BitmapSource,CancellationToken,Task<bool>> submit){
            if(!CanEditCapture||!HasCaptureRegion||dragging||submit==null)return false;
            bool surfaceEnabled=surface.IsEnabled,toolbarEnabled=toolbar.IsEnabled,propertiesEnabled=properties.IsEnabled;
            bool paused=false;
            collecting=true;
            try{
                CommitText();
                if(!ValidateCaptureTextBounds())return false;
                // Freeze the visible crop before yielding to a pending translation.
                var image=surface.Export();
                PauseForDelivery();paused=true;
                surface.IsEnabled=toolbar.IsEnabled=properties.IsEnabled=false;
                TranslationStatus(pending);
                var delivery=await CaptureDelivery.SendAsync(image,submit,outputLifetime.Token);
                if(!closed){
                    if(delivery.Completed)Close();
                    else TranslationStatus(delivery.Retained("截图"));
                }
                return delivery.Completed;
            }catch(Exception error){
                if(!closed)TranslationStatus("截图已保留。"+error.Message);
                return false;
            }finally{
                collecting=false;
                if(!closed){
                    surface.IsEnabled=surfaceEnabled;toolbar.IsEnabled=toolbarEnabled;properties.IsEnabled=propertiesEnabled;
                    UpdateCapturePropertyPresentation();RefreshCaptureToolbarHistory();
                    if(paused)RestoreAfterDelivery();
                }
            }
        }
        Task<bool> PinSelectionAsync(BitmapSource image,CancellationToken cancel){
            var crop=Geometry.PixelCrop(surface.Selection,surface.ScaleX,surface.ScaleY,shot.Image.PixelWidth,shot.Image.PixelHeight);
            return OutputActions.Pin(image,new Int32Rect(shot.Bounds.X+crop.X,shot.Bounds.Y+crop.Y,crop.Width,crop.Height),cancel);
        }
        Task<bool> SendSelectionAsync(string action){
            if(!CanEditCapture||!CaptureDelivery.Allows(action,captureFeatures))return Task.FromResult(false);
            var submit=CaptureDelivery.Destination(action,this,OutputActions,PinSelectionAsync);
            if(submit==null){
                TranslationStatus("素材库暂不可用，截图已保留。");
                return Task.FromResult(false);
            }
            var message=CaptureDelivery.Pending(action);
            if(action!="save")return RunCaptureOutputAsync(message,submit);
            return RunCaptureOutputAsync(message,async(image,cancel)=>{
                bool previous=Topmost;
                try{
                    if(previous)Topmost=false;
                    return await submit(image,cancel);
                }finally{if(!closed&&previous)Topmost=true;}
            });
        }
        internal Task<bool> CopyCaptureAsync(){return SendSelectionAsync("copy");}
        internal Task<bool> SaveCaptureAsync(){return SendSelectionAsync("save");}
        internal Task<bool> PinCaptureAsync(){return SendSelectionAsync("pin");}
        internal Task<bool> CollectToLibraryAsync(){return SendSelectionAsync("collect");}
        async void Copy(){await CopyCaptureAsync();}
        async void Save(){await SaveCaptureAsync();}
        async void Pin(){await PinCaptureAsync();}
        async void CollectToLibrary(){await CollectToLibraryAsync();}

        void ReadText(bool translate){
            if(!CanEditCapture||!HasCaptureRegion||dragging||(translate?!captureFeatures.Translation:!captureFeatures.Ocr))return;
            if(translate){TranslateInPlace();return;}
            if(imageTranslationResult!=null){ViewFullTranslation();return;}
            Guard(()=>{
                // Recognition already completed even if the provider or bitmap layout did
                // not. Hand off only this exact crop's OCR; do not start a second worker.
                var knownPage=recognizedSelection==surface.Selection?recognizedPage:null;
                OpenCaptureTextViewer(new TextWindow(surface.Export(false,false),translationTarget,knownPage,null,null,
                    allowTranslation:captureFeatures.Translation,allowPin:captureFeatures.Pin,captureProvider:SelectedProvider));
            });
        }
        internal void OpenCaptureTextViewer(TextWindow viewer){
            if(viewer==null)throw new ArgumentNullException("viewer");
            if(!CanEditCapture||captureTextViewer!=null){viewer.Close();return;}
            captureTextViewer=viewer;
            try{
                SuspendCaptureOverlay();
                if(PresentTextViewer!=null)PresentTextViewer(viewer);else ShowCaptureTextViewer(viewer);
                // The output owns a frozen image now. Completing OCR ends this
                // screenshot on every monitor; F1 can immediately start anew.
                if(!closed&&captureTextViewer==viewer){DetachCaptureTextViewer();Close();}
            }catch{
                if(captureTextViewer==viewer){captureTextViewer=null;viewer.Close();}
                if(!closed){ResumeCaptureOverlay();FocusCaptureOverlay();}
                throw;
            }
        }
        void ShowCaptureTextViewer(TextWindow viewer){
            var working=System.Windows.Forms.Screen.FromRectangle(shot.Bounds).WorkingArea;
            double scaleX=surface.ActualWidth>0?shot.Bounds.Width/surface.ActualWidth:1;
            double scaleY=surface.ActualHeight>0?shot.Bounds.Height/surface.ActualHeight:1;
            var placement=TextViewerBounds(working,scaleX,scaleY);
            viewer.WindowStartupLocation=WindowStartupLocation.Manual;
            viewer.MinWidth=Math.Min(viewer.MinWidth,placement.Width/scaleX);viewer.MinHeight=Math.Min(viewer.MinHeight,placement.Height/scaleY);
            viewer.Width=placement.Width/scaleX;viewer.Height=placement.Height/scaleY;
            // Set native pixels, not mixed-DPI logical desktop coordinates.
            viewer.SourceInitialized+=(sender,args)=>Native.SetWindowPos(new WindowInteropHelper(viewer).Handle,IntPtr.Zero,placement.X,placement.Y,placement.Width,placement.Height,0x0014);
            viewer.Show();viewer.Activate();
        }
        internal static Int32Rect TextViewerBounds(System.Drawing.Rectangle work,double scaleX,double scaleY){
            if(work.Width<=0||work.Height<=0)throw new ArgumentException("显示区域无效。");
            if(double.IsNaN(scaleX)||double.IsInfinity(scaleX)||scaleX<=0)scaleX=1;
            if(double.IsNaN(scaleY)||double.IsInfinity(scaleY)||scaleY<=0)scaleY=1;
            int width=Math.Max(1,(int)Math.Min(1120*scaleX,work.Width*.92));
            int height=Math.Max(1,(int)Math.Min(620*scaleY,work.Height*.88));
            return new Int32Rect(work.Left+(work.Width-width)/2,work.Top+(work.Height-height)/2,width,height);
        }
        internal bool FocusCaptureTextViewer(){
            if(captureTextViewer==null||!captureTextViewer.IsVisible)return false;
            if(captureTextViewer.WindowState==WindowState.Minimized)captureTextViewer.WindowState=WindowState.Normal;
            captureTextViewer.Activate();return true;
        }
        internal bool HasCaptureTextViewer {get{return captureTextViewer!=null;}}
        internal void DetachCaptureTextViewer(){
            var viewer=captureTextViewer;captureTextViewer=null;
            if(viewer!=null)viewer.DetachCaptureReturn();
        }
        void DisposeCaptureOutput(){
            outputLifetime.Cancel();outputLifetime.Dispose();
            var viewer=captureTextViewer;captureTextViewer=null;
            if(viewer!=null)viewer.Close();
        }
    }
}
