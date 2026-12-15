using System;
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
    public sealed partial class CaptureWindow : Window {
        readonly Snapshot shot;
        // A running capture owns one feature snapshot. Preferences changed in
        // another window apply to the next capture, never halfway through a gesture.
        internal readonly CaptureFeatures captureFeatures;
        readonly Grid root=new Grid();
        readonly Canvas overlay=new Canvas();
        readonly ScreenshotSurface surface=new ScreenshotSurface();
        readonly StackPanel toolbar=new StackPanel {Orientation=Orientation.Horizontal};
        readonly StackPanel properties=new StackPanel {Orientation=Orientation.Horizontal};
        readonly StackPanel lineModes=new StackPanel {Orientation=Orientation.Horizontal,Visibility=Visibility.Collapsed};
        readonly Dictionary<string,Button> lineModeButtons=new Dictionary<string,Button>();
        readonly Border toolbarCard,propertiesCard;
        readonly TextBlock widthLabel=new TextBlock { VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,0),FontSize=12 };
        readonly Dictionary<string,Button> tools=new Dictionary<string,Button>();
        readonly Stack<Annotation> redo=new Stack<Annotation>();
        string tool="select";
        string lineKind="arrow";
        string arrowStyle="filled";
        Point down;
        Rect oldSelection;
        bool dragging;
        int resize=-1;
        bool moving;
        bool pointerForceNew;
        CaptureTargets snapTargets;
        CaptureVisualRegions visualTargets;
        CancellationTokenSource visualTargetCancel;
        readonly SnapSelection snap=new SnapSelection();
        readonly CaptureSnapHover snapHover=new CaptureSnapHover();
        bool selectingNew;
        Annotation last;
        TextBox textEditor;
        Button translateButton;
        string translationTarget="zh";
        readonly TextBlock translationStatus=new TextBlock {Foreground=Brushes.White,Background=Ui.Brush("#E025302B"),Padding=new Thickness(9,5,9,5),MaxWidth=420,TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed};
        CancellationTokenSource translationCancel;
        ImageTranslationResult imageTranslationResult;
        OcrPage imageTranslationPage;
        // A capture owns an immutable screenshot. Reuse successful recognition on
        // network retry or language switch, but never for a different crop.
        Rect recognizedSelection=Rect.Empty;
        OcrPage recognizedPage;
        internal Func<BitmapSource,IList<TranslationRegion>,IList<string>,CancellationToken,System.Threading.Tasks.Task<ImageTranslationResult>> RenderCaptureTranslation=ImageTranslation.RenderAsync;
        BitmapSource imageTranslationSource;
        string imageTranslationProvider,imageTranslationTarget;
        bool closed,collecting;
        readonly System.Windows.Threading.DispatcherTimer cursorLabelTimer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(850)};
        public CaptureWindow(Snapshot snapshot) : this(snapshot,null) {}
        internal CaptureWindow(Snapshot snapshot,CaptureTargets targets,CaptureFeatures features=null) {
            if(snapshot==null||snapshot.Image==null)throw new ArgumentNullException("snapshot");
            captureFeatures=(features??AppState.Settings.CaptureFeatures??new CaptureFeatures()).Copy();
            snapTargets=captureFeatures.SmartSelection?targets:null;
            shot=snapshot;
            surface.Image=shot.Image;

            Title="Nook · 截图";
            WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.NoResize;
            ShowInTaskbar=ShowActivated=false;
            Topmost=true;
            Background=Brushes.Black;
            Cursor=Cursors.Cross;
            FontFamily=new FontFamily("Microsoft YaHei UI");
            UseLayoutRounding=true;
            root.Children.Add(surface);
            root.Children.Add(overlay);
            Content=root;
            toolbarCard=CreateToolCard(toolbar);
            propertiesCard=CreateToolCard(properties);
            BuildWorkspace();
            ConnectWorkspace();
        }
        Border CreateToolCard(StackPanel toolsHost){
            var card=Ui.Card(toolsHost);
            card.Cursor=Cursors.Arrow;
            card.CornerRadius=new CornerRadius(10);
            card.Visibility=Visibility.Collapsed;
            overlay.Children.Add(card);
            return card;
        }
        void ConnectWorkspace(){
            SourceInitialized+=(s,e)=>Native.SetWindowPos(new WindowInteropHelper(this).Handle,Native.Topmost,
                shot.Bounds.X,shot.Bounds.Y,shot.Bounds.Width,shot.Bounds.Height,0x0050);
            Loaded+=FirstFrame;
            Closed+=ReleaseWorkspace;
            MouseEnter+=(s,e)=>{if(AppState.CanFocusCaptureFromPointer(this))FocusCaptureOverlay();};
            surface.MouseLeftButtonDown+=Down;
            surface.MouseMove+=Move;
            surface.MouseLeftButtonUp+=Up;
            surface.MouseWheel+=Wheel;
            surface.MouseRightButtonDown+=(s,e)=>{CancelFromPointer();e.Handled=true;};
            surface.LostMouseCapture+=(s,e)=>{if(dragging)CancelCaptureStep();};
            surface.MouseLeave+=(s,e)=>{
                if(dragging)return;
                surface.BrushPoint=null;
                surface.ShowBrushSize=false;
                ClearSnap();
                surface.InvalidateVisual();
            };
            strokeSaveTimer.Tick+=(s,e)=>FlushStrokeSettings();
            cursorLabelTimer.Tick+=(s,e)=>{cursorLabelTimer.Stop();surface.ShowBrushSize=false;surface.InvalidateVisual();};
            PreviewKeyDown+=KeyDownHandler;
            PreviewKeyUp+=(s,e)=>{if(e.Key==Key.LeftCtrl||e.Key==Key.RightCtrl)UpdateSnap(Mouse.GetPosition(surface));};
            SizeChanged+=(s,e)=>{PositionTools();surface.InvalidateVisual();};
            if(captureFeatures.Translation)AppState.TranslationProviderChanged+=RefreshProvider;
        }
        void FirstFrame(object sender,RoutedEventArgs e){
            if(closed)return;
            UpdateSnap(Mouse.GetPosition(surface));
            surface.InvalidateVisual();
            if(snapTargets!=null)Dispatcher.BeginInvoke(new Action(PrepareVisualTargets),System.Windows.Threading.DispatcherPriority.Background);
            if(string.IsNullOrEmpty(shot.ColorWarning))return;
            translationStatus.Text="HDR 兼容采集暂不可用，当前截图颜色可能有偏差。";
            translationStatus.Visibility=Visibility.Visible;
            Canvas.SetLeft(translationStatus,16);
            Canvas.SetTop(translationStatus,Math.Max(16,surface.ActualHeight-48));
        }
        void ReleaseWorkspace(object sender,EventArgs e){
            if(closed)return;
            closed=true;
            AppState.TranslationProviderChanged-=RefreshProvider;
            captureClock.Tick-=UpdateClock;
            cursorLabelTimer.Stop();
            captureMoreMenu.IsOpen=false;
            if(visualTargetCancel!=null)visualTargetCancel.Cancel();
            ResetTranslation();
            recognizedPage=null;
            FlushStrokeSettings();
            DisposeCaptureOutput();
            DisposeScrollingCapture();
            snapTargets=null;
            visualTargets=null;
            ClearSnap();
            ClearTextState();
            surface.Image=null;
            surface.Marks.Clear();
            surface.Draft=null;
            redo.Clear();
            last=null;
            shot.Image=null;
            AppState.CaptureClosed(this);
        }
        async void PrepareVisualTargets(){
            if(!captureFeatures.SmartSelection||closed||visualTargetCancel!=null||visualTargets!=null||shot.Image==null)return;
            var cancel=new CancellationTokenSource();visualTargetCancel=cancel;
            var image=shot.Image;var bounds=shot.Bounds;
            try{
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                // First paint and manual selection never wait for card detection.
                // Frozen snapshot pixels are safe to analyse on a worker; only the
                // resulting rectangles return to this window's dispatcher.
                var regions=await System.Threading.Tasks.Task.Run(()=>CaptureVisualRegions.Read(image,bounds,cancel.Token));
                if(closed||cancel.IsCancellationRequested)return;
                visualTargets=regions;
                // Do not replace a wheel-chosen target or an in-progress gesture.
                // New geometry participates naturally on the next pointer move.
            }catch(OperationCanceledException){}
            catch{ /* Native targets and manual capture remain available. */ }
            finally{if(visualTargetCancel==cancel)visualTargetCancel=null;cancel.Dispose();}
        }
        void ClearSnap(){snap.Candidate=Rect.Empty;snapHover.Clear();if(!surface.HoverSelection.IsEmpty){surface.HoverSelection=Rect.Empty;surface.InvalidateVisual();}}
        void UpdateSnap(Point point){
            if(!captureFeatures.SmartSelection||dragging||tool!="select"||!surface.Selection.IsEmpty||snapTargets==null||(Keyboard.Modifiers&ModifierKeys.Control)!=0||surface.ActualWidth<=0||surface.ActualHeight<=0){ClearSnap();return;}
            var screen=new Rect(shot.Bounds.X,shot.Bounds.Y,shot.Bounds.Width,shot.Bounds.Height);
            var physical=new Point(screen.X+point.X*screen.Width/surface.ActualWidth,screen.Y+point.Y*screen.Height/surface.ActualHeight);
            Rect visible;var choices=snapTargets.At(physical,screen,visualTargets,out visible);
            var candidate=snapHover.Update(choices,visible,physical,screen.Width/surface.ActualWidth,screen.Height/surface.ActualHeight);
            ApplySnap(candidate);
        }
        void ApplySnap(Rect physical){
            if(!captureFeatures.SmartSelection){ClearSnap();return;}
            snap.Candidate=CaptureTargets.ToLocal(physical,shot.Bounds,surface.ActualWidth,surface.ActualHeight);
            if(surface.HoverSelection!=snap.Candidate){surface.HoverSelection=snap.Candidate;surface.InvalidateVisual();}
        }
        void AddTool(string id,string title) {if(!captureFeatures.AllowsTool(id))return;var b=Ui.Tool(id=="arrow"?CurrentLineMode:id,title+(id=="pen"?" · 连续画图，右键 / V 调整旧标注":" · 点旧标注直接调整，Alt+拖动叠画"),()=>SetTool(id=="arrow"?lineKind:id));b.Name="CaptureTool_"+id;tools[id]=b;toolbar.Children.Add(b);}
        internal string SelectedTool {get{return tool;}}
        void SetTool(string name) {
            if(!CanEditCapture||!captureFeatures.AllowsTool(name))return;
            ResetStrokeWheel();FinishShapeGesture();FinishTextGesture();CommitText();tool=name;last=null;if(name!="select"&&(name!="text"||surface.SelectedAnnotation!=null))SelectText(null);else last=SelectedAnnotation;surface.ShowHandles=true;Cursor=Cursors.Arrow;UpdateBrushCursor(Mouse.GetPosition(surface));
            bool linear=name=="arrow"||name=="line";if(linear){lineKind=name;tools["arrow"].Content=new ToolIcon(CurrentLineMode);tools["arrow"].ToolTip=(name=="line"?"直线 · L":CaptureLineTitle(CurrentLineMode)+" · A")+" · 下方切换 · Ctrl+滚轮调粗细 · 点旧标注直接调整，Alt+拖动叠画";System.Windows.Automation.AutomationProperties.SetName(tools["arrow"],tools["arrow"].ToolTip.ToString());}
            lineModes.Visibility=linear?Visibility.Visible:Visibility.Collapsed;
            foreach(var kv in lineModeButtons)Ui.SetActive(kv.Value,kv.Key==CurrentLineMode);
            foreach(var kv in tools)Ui.SetActive(kv.Value,kv.Key==(linear?"arrow":name));PositionTools();surface.InvalidateVisual();
        }
        void UpdateWidth(){UpdateCapturePropertyPresentation();}
        void HideTools(){toolbarCard.Visibility=Visibility.Collapsed;propertiesCard.Visibility=Visibility.Collapsed;}
        void PositionTools(){
            if(closed)return;
            AppState.SyncCaptureSelection(this);
            if(dragging){HideTools();return;}
            PositionAdaptiveTools();
        }
        void Undo(){if(!CanEditCapture)return;CommitText();UndoAnnotation();}
        void Redo(){if(!CanEditCapture)return;CommitText();RedoAnnotation();}
        void KeyDownHandler(object s,KeyEventArgs e){
            var key=e.Key==Key.System&&e.SystemKey==Key.F10?Key.F10:e.Key;
            if(CanEditCapture&&!dragging&&textEditor==null&&!surface.Selection.IsEmpty&&Keyboard.Modifiers==ModifierKeys.Control){
                if(key==Key.T&&captureFeatures.Translation){ReadText(true);e.Handled=true;return;}
                if(key==Key.E&&captureFeatures.Ocr){ReadText(false);e.Handled=true;return;}
            }
            if(HandleCaptureKey(key,Keyboard.Modifiers))e.Handled=true;
        }
        void Guard(Action f){if(!CanEditCapture)return;try{CommitText();f();}catch(Exception ex){if(!closed)TranslationStatus("未完成，截图已保留："+ex.Message);}}
    }
}
