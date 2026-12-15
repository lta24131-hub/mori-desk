using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QingJie {
    // The helper has already stopped when this viewer takes ownership. Scrolling,
    // changing scale and retrying exports only use the verified, full-size image.
    internal sealed class ScrollCapturePreviewWindow : Window {
        BitmapSource image;
        readonly Image preview=new Image {Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top};
        readonly ScrollViewer viewport=new ScrollViewer {
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            CanContentScroll=false,Padding=new Thickness(16)
        };
        readonly TextBlock status=new TextBlock {VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        readonly TextBlock progress=new TextBlock {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};
        readonly StackPanel actions=new StackPanel {Orientation=Orientation.Horizontal};
        readonly Button zoom;
        readonly CaptureFeatures captureFeatures;
        readonly CancellationTokenSource outputLifetime=new CancellationTokenSource();
        bool collecting,closed,actualSize;
        Int32Rect? pinBounds;
        internal ICaptureOutputActions OutputActions=new CaptureOutputActions();
        internal Func<BitmapSource,CancellationToken,Task> PinImageAsync=(pixels,cancel)=>{
            if(AppState.Pins==null||AppState.Quitting)throw new InvalidOperationException("贴图服务暂不可用，请稍后重试。");
            return AppState.Pins.NewAsync(pixels,cancel);
        };

        internal ScrollCapturePreviewWindow(BitmapSource source,CaptureFeatures features=null){
            if(source==null)throw new ArgumentNullException("image");
            image=source;captureFeatures=(features??new CaptureFeatures()).Copy();
            Title="Nook · 长截图预览";Icon=Ui.AppIcon;
            Width=900;Height=720;MinWidth=420;MinHeight=260;
            WindowStartupLocation=WindowStartupLocation.CenterScreen;FontFamily=new FontFamily("Microsoft YaHei UI");
            Ui.Theme(this,Control.BackgroundProperty,"Panel");
            Ui.Theme(this,Control.ForegroundProperty,"Text");
            var root=new DockPanel();
            var bar=new DockPanel {Margin=new Thickness(10,6,10,6),LastChildFill=false};
            zoom=Command("原始大小","原始大小 · Ctrl+1",()=>SetActualSize(!actualSize));
            DockPanel.SetDock(zoom,Dock.Left);bar.Children.Add(zoom);
            if(captureFeatures.Pin&&AppState.Pins!=null)
                actions.Children.Add(Command("贴图","贴到屏幕",async()=>await Pin()));
            if(captureFeatures.Collect&&MoriDesk.DeskRuntime.CollectImage!=null)
                actions.Children.Add(Command("收藏","收藏到素材库",async()=>await Collect()));
            actions.Children.Add(Command("保存…","保存长截图 · Ctrl+S",async()=>await OutputAsync("save")));
            actions.Children.Add(Command("复制","复制长截图 · Ctrl+C",async()=>await OutputAsync("copy"),true));
            DockPanel.SetDock(actions,Dock.Right);bar.Children.Add(actions);
            var header=new Border {Child=bar,BorderThickness=new Thickness(0,0,0,1)};
            Ui.Theme(header,Border.BackgroundProperty,"Surface");Ui.Theme(header,Border.BorderBrushProperty,"Divider");
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);

            var footer=new DockPanel {Margin=new Thickness(16,9,16,9)};
            Ui.Theme(progress,TextBlock.ForegroundProperty,"Accent");
            Ui.Theme(status,TextBlock.ForegroundProperty,"Muted");
            DockPanel.SetDock(progress,Dock.Right);footer.Children.Add(progress);footer.Children.Add(status);
            DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            SetNotice(null);
            RenderOptions.SetBitmapScalingMode(preview,BitmapScalingMode.HighQuality);
            preview.Source=image;preview.Width=image.PixelWidth;preview.MaxWidth=820;
            viewport.Content=preview;root.Children.Add(viewport);Content=root;
            viewport.ScrollChanged+=OnScroll;
            PreviewKeyDown+=OnKey;
            Closed+=(sender,args)=>{
                closed=true;viewport.ScrollChanged-=OnScroll;
                preview.Source=null;image=null;
                outputLifetime.Cancel();outputLifetime.Dispose();
            };
        }
        static Button Command(string text,string hint,Action click,bool primary=false){
            var button=Ui.TextButton(text,click,primary);
            button.Padding=new Thickness(10,6,10,6);button.Margin=new Thickness(3);
            button.ToolTip=hint;AutomationProperties.SetName(button,hint);
            return button;
        }
        internal void SetPinBounds(Int32Rect bounds){pinBounds=bounds;}
        internal void SetNotice(string notice){
            if(closed)return;
            status.Text=image.PixelWidth+" × "+image.PixelHeight+"   ·   "+(string.IsNullOrWhiteSpace(notice)?"滚动查看长截图":notice);
        }
        void OnScroll(object sender,ScrollChangedEventArgs args){
            if(closed)return;
            // ScrollViewer reports its measured content port excluding padding
            // and bars. A raw Window width here would crop the last column.
            if(!actualSize&&viewport.ViewportWidth>0)preview.MaxWidth=viewport.ViewportWidth;
            progress.Text=viewport.ScrollableHeight>0?Math.Round(100*viewport.VerticalOffset/viewport.ScrollableHeight)+"%":"";
        }
        internal void SetActualSize(bool actual){
            if(closed||actualSize==actual)return;
            double anchor=viewport.ExtentHeight>0?(viewport.VerticalOffset+viewport.ViewportHeight/2)/viewport.ExtentHeight:0;
            bool atTop=viewport.VerticalOffset<1;
            actualSize=actual;
            var source=PresentationSource.FromVisual(this);
            double dpi=source==null||source.CompositionTarget==null?1:source.CompositionTarget.TransformToDevice.M11;
            preview.Width=actualSize?image.PixelWidth/Math.Max(.1,dpi):image.PixelWidth;
            preview.MaxWidth=actualSize||viewport.ViewportWidth<=0?double.PositiveInfinity:viewport.ViewportWidth;
            zoom.Content=actualSize?"适应宽度":"原始大小";
            zoom.ToolTip=actualSize?"适应宽度 · Ctrl+0":"原始大小 · Ctrl+1";
            AutomationProperties.SetName(zoom,(string)zoom.ToolTip);
            viewport.UpdateLayout();
            if(!atTop)viewport.ScrollToVerticalOffset(Math.Max(0,anchor*viewport.ExtentHeight-viewport.ViewportHeight/2));
            if(!actualSize)viewport.ScrollToHorizontalOffset(0);
        }
        void OnKey(object sender,KeyEventArgs e){
            if(e.Key==Key.Escape){e.Handled=true;Close();return;}
            if(Keyboard.Modifiers!=ModifierKeys.Control)return;
            switch(e.Key){
                case Key.D0:case Key.NumPad0:SetActualSize(false);break;
                case Key.D1:case Key.NumPad1:SetActualSize(true);break;
                case Key.C:StartOutput("copy");break;
                case Key.S:StartOutput("save");break;
                case Key.D:StartOutput("collect");break;
                default:return;
            }
            e.Handled=true;
        }
        async void StartOutput(string action){await OutputAsync(action);}
        async Task<bool> PinSourceAsync(BitmapSource pixels,CancellationToken cancel){
            if(pinBounds.HasValue)return await OutputActions.Pin(pixels,pinBounds.Value,cancel);
            await PinImageAsync(pixels,cancel);return true;
        }
        internal Task Pin(){return OutputAsync("pin");}
        Task Collect(){return OutputAsync("collect");}
        internal async Task OutputAsync(string action){
            if(closed||collecting||!CaptureDelivery.Allows(action,captureFeatures))return;
            var submit=CaptureDelivery.Destination(action,this,OutputActions,PinSourceAsync);
            if(submit==null)return;
            collecting=true;actions.IsEnabled=false;
            try{
                SetNotice(CaptureDelivery.Pending(action));
                var result=await CaptureDelivery.SendAsync(image,submit,outputLifetime.Token);
                if(closed)return;
                if(result.Completed)Close();else SetNotice(result.Retained("长截图"));
            }finally{
                collecting=false;
                if(!closed)actions.IsEnabled=true;
            }
        }
    }
}
