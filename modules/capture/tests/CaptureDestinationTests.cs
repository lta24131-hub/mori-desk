using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QingJie;

// Only unshown windows, generated pixels and in-memory destinations. No file
// pickers, clipboard, capture helper, desktop input or user data are involved.
internal static class CaptureDestinationTests {
    static T Field<T>(object item,string name){
        return (T)item.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(item);
    }
    static void Wait(Task task){
        var until=DateTime.UtcNow.AddSeconds(5);
        while(!task.IsCompleted&&DateTime.UtcNow<until){
            var frame=new DispatcherFrame();
            // Exit after application-idle callbacks. A Background sentinel
            // would starve the very continuations this fixture is awaiting.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.SystemIdle,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);
        }
        if(!task.IsCompleted)throw new TimeoutException("Destination test timed out.");
        task.GetAwaiter().GetResult();
    }
    static BitmapSource Pixels(){
        var image=BitmapSource.Create(240,720,96,96,PixelFormats.Bgra32,null,new byte[240*720*4],240*4);
        image.Freeze();return image;
    }
    sealed class Destination : ICaptureOutputActions {
        internal BitmapSource Source;
        internal Window Owner;
        internal Int32Rect Bounds;
        internal int Calls;
        internal CancellationToken Token;
        internal Func<Task<bool>> Finish=()=>Task.FromResult(false);
        Task<bool> Receive(BitmapSource pixels,CancellationToken token){
            Calls++;Source=pixels;Token=token;return Finish();
        }
        public Task<bool> Copy(BitmapSource pixels,CancellationToken token){return Receive(pixels,token);}
        public Task<bool> Save(BitmapSource pixels,Window owner,CancellationToken token){Owner=owner;return Receive(pixels,token);}
        public Task<bool> Pin(BitmapSource pixels,Int32Rect bounds,CancellationToken token){Bounds=bounds;return Receive(pixels,token);}
    }
    internal static void Run(Action<bool,string> check){
        var context=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try{Outcomes(check);Preview(check);Reentry(check);Wait(TranslationDuringSave(check));}
        finally{SynchronizationContext.SetSynchronizationContext(context);}
    }
    static void Outcomes(Action<bool,string> check){
        var source=Pixels();int calls=0;
        var disabled=new CaptureFeatures {Pin=false,Collect=false};
        check(!CaptureDelivery.Allows("pin",disabled)&&!CaptureDelivery.Allows("collect",disabled)&&
            !CaptureDelivery.Allows("unknown",disabled)&&CaptureDelivery.Allows("save",disabled),
            "destination policy rejects disabled and unrecognized actions while retaining Save");
        using(var cancel=new CancellationTokenSource()){
            cancel.Cancel();
            var stopped=CaptureDelivery.SendAsync(source,(image,token)=>{calls++;return Task.FromResult(true);},cancel.Token).GetAwaiter().GetResult();
            check(calls==0&&!stopped.Completed&&stopped.Reply().status=="cancelled","cancelled owner never starts a destination");
        }
        var missing=CaptureDelivery.SendAsync(source,null,CancellationToken.None).GetAwaiter().GetResult();
        check(!missing.Completed&&missing.Reply().status=="error","a missing destination cannot acknowledge an output");
        var failure=CaptureDelivery.SendAsync(source,(image,token)=>{throw new IOException("write failed");},CancellationToken.None).GetAwaiter().GetResult();
        check(failure.Reply().message=="write failed"&&failure.Retained("截图").Contains("已保留"),"error details survive both helper reply and inline recovery");
    }
    static void Preview(Action<bool,string> check){
        var source=Pixels();
        var receipt=new TaskCompletionSource<bool>();
        var destination=new Destination {Finish=()=>receipt.Task};
        var window=new ScrollCapturePreviewWindow(source,new CaptureFeatures {Pin=true,Collect=false}){OutputActions=destination};
        try{
            window.SetActualSize(true);window.SetActualSize(false);
            check(ReferenceEquals(Field<Image>(window,"preview").Source,source)&&new WindowInteropHelper(window).Handle==IntPtr.Zero,
                "switching between fit and actual size keeps the original pixels without materializing a native preview");
            var save=window.OutputAsync("save");
            Wait(window.OutputAsync("copy"));Wait(window.Pin());
            check(destination.Calls==1&&destination.Owner==window&&ReferenceEquals(destination.Source,source)&&!save.IsCompleted,
                "recovered save receives a full-resolution image once and blocks interleaved copy and pin");
            receipt.SetResult(false);Wait(save);
            check(!Field<bool>(window,"closed")&&Field<TextBlock>(window,"status").Text.Contains("长截图已保留"),
                "dismissing Save As keeps the long screenshot available");
            receipt=new TaskCompletionSource<bool>();
            var copy=window.OutputAsync("copy");receipt.SetException(new IOException("synthetic copy failure"));Wait(copy);
            check(destination.Calls==2&&Field<StackPanel>(window,"actions").IsEnabled&&Field<TextBlock>(window,"status").Text.Contains("synthetic copy failure"),
                "failed asynchronous copy releases the same viewer for retry");
            var bounds=new Int32Rect(-600,24,120,360);window.SetPinBounds(bounds);
            destination.Finish=()=>Task.FromResult(true);Wait(window.Pin());
            check(destination.Calls==3&&destination.Bounds==bounds&&ReferenceEquals(destination.Source,source)&&Field<bool>(window,"closed"),
                "recovered pin retains the original monitor anchor and all image pixels");
        }finally{if(!Field<bool>(window,"closed"))window.Close();}
        var closing=new ScrollCapturePreviewWindow(source){OutputActions=destination};
        try{
            receipt=new TaskCompletionSource<bool>();destination.Finish=()=>receipt.Task;
            var copy=closing.OutputAsync("copy");closing.Close();
            check(destination.Token.IsCancellationRequested&&Field<BitmapSource>(closing,"image")==null,
                "closing the recovery window cancels pending copy and drops its bitmap reference");
            receipt.SetCanceled();Wait(copy);Wait(closing.OutputAsync("save"));
            check(destination.Calls==4&&!Field<bool>(closing,"collecting"),"late clipboard cancellation cannot reopen the preview or issue another export");
        }finally{if(!Field<bool>(closing,"closed"))closing.Close();}
    }
    static async Task TranslationDuringSave(Action<bool,string> check){
        var previous=AppState.Settings;
        var pixels=Pixels();
        var save=new TaskCompletionSource<bool>();
        var stale=new TaskCompletionSource<string[]>();
        var destination=new Destination {Finish=()=>save.Task};
        CaptureWindow editor=null;
        try{
            AppState.Settings=new Preferences {TranslationProvider="tencent"};
            editor=new CaptureWindow(new Snapshot{Image=pixels,Bounds=new System.Drawing.Rectangle(0,0,240,720)},null,
                new CaptureFeatures{Translation=true,Ocr=true,SmartSelection=false}){OutputActions=destination};
            var surface=Field<ScreenshotSurface>(editor,"surface");
            surface.Measure(new Size(240,720));surface.Arrange(new Rect(0,0,240,720));
            surface.Selection=new Rect(20,30,160,220);
            var page=new OcrPage();
            page.Words.Add(new WordBox{Text="Landscape",Line=0,Box=new Rect(8,8,90,18)});
            OcrService.IndexText(page);
            var started=new TaskCompletionSource<bool>();
            var rendered=new TaskCompletionSource<bool>();
            int reads=0,sends=0,layouts=0;
            CancellationToken first=CancellationToken.None;
            editor.ReadCaptureOcr=(source,token)=>{reads++;return Task.FromResult(page);};
            editor.TranslateCaptureText=(texts,token,target,provider)=>{
                if(++sends==1){first=token;started.TrySetResult(true);return stale.Task;}
                return Task.FromResult(new[]{"风景"});
            };
            editor.RenderCaptureTranslation=(source,regions,values,token)=>{
                layouts++;rendered.TrySetResult(true);
                return Task.FromResult(new ImageTranslationResult{Image=source,Transcript=values[0]});
            };
            Field<Button>(editor,"translateButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await started.Task;
            var output=editor.SaveCaptureAsync();
            check(first.IsCancellationRequested&&!output.IsCompleted&&destination.Calls==1,
                "opening Save As pauses the in-flight translation after taking an output snapshot");
            stale.SetResult(new[]{"过期的结果"});
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var status=Field<TextBlock>(editor,"translationStatus");
            check(!surface.ShowTranslation&&layouts==0&&status.Text.Contains("保存位置"),
                "a late provider reply cannot overwrite the pending destination status or image");
            save.SetResult(false);await output;await rendered.Task;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(surface.ShowTranslation&&reads==1&&sends==2&&layouts==1&&
                Field<ImageTranslationResult>(editor,"imageTranslationResult").Transcript=="风景",
                "cancelling the picker resumes the unfinished provider request without a second OCR pass");
            destination.Finish=()=>Task.FromResult(false);
            await editor.SaveCaptureAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(surface.ShowTranslation&&reads==1&&sends==2&&layouts==1&&status.Text.Contains("复制译文"),
                "a subsequent cancelled save restores the completed image and its actions without retranslating");
        }finally{
            stale.TrySetCanceled();save.TrySetCanceled();
            if(editor!=null&&!Field<bool>(editor,"closed"))editor.Close();
            AppState.Settings=previous;
        }
    }
    static void Reentry(Action<bool,string> check){
        var pixels=Pixels();var shot=new Snapshot {Image=pixels,Bounds=new System.Drawing.Rectangle(-240,0,240,720)};
        var editor=new CaptureWindow(shot,null,new CaptureFeatures{Scrolling=true,SmartSelection=false});
        var destination=new Destination();editor.OutputActions=destination;
        var source=Field<ScreenshotSurface>(editor,"surface");
        var pending=new TaskCompletionSource<ExternalScrollResult>();
        ExternalScrollCaptureSession active=null;int runs=0;
        editor.RunScrollSession=(session,send,handoff)=>{active=session;runs++;return pending.Task;};
        try{
            source.Measure(new Size(240,720));source.Arrange(new Rect(0,0,240,720));
            source.Selection=new Rect(20,30,160,220);
            editor.Topmost=false;Wait(editor.SaveCaptureAsync());
            check(!editor.Topmost&&destination.Calls==1&&editor.CanEditCapture,"cancelled save restores the owner's original stacking preference");
            var start=editor.StartScrollingCaptureAsync();
            Wait(editor.StartScrollingCaptureAsync());Wait(editor.CopyCaptureAsync());
            check(runs==1&&editor.IsScrollingCapture&&!editor.CanEditCapture&&destination.Calls==1,"pending scroll startup rejects duplicate sessions and short-image copy");
            pending.SetResult(null);Wait(start);
            check(active!=null&&active.IsDisposed&&editor.CanEditCapture&&ReferenceEquals(source.Image,pixels)&&source.Selection==new Rect(20,30,160,220),
                "missing terminal result releases the failed session and restores the original crop");
            pending=new TaskCompletionSource<ExternalScrollResult>();
            var second=editor.StartScrollingCaptureAsync();editor.Close();
            pending.SetResult(new ExternalScrollResult{status="error",message="late"});Wait(second);
            check(runs==2&&active.IsDisposed&&source.Image==null&&Field<bool>(editor,"closed"),
                "a late scroll error cannot restore the old editor after closing");
        }finally{pending.TrySetCanceled();if(!Field<bool>(editor,"closed"))editor.Close();}
    }
}
