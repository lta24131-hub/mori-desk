using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QingJie;

namespace MoriDesk {
    // Separate /main for the portable capture build. Do not start the shell,
    // its single-instance handoff, browser bridge, tray or shortcut listener.
    public static class CapturePreview {
        [STAThread]
        public static int Main(string[] args){
            bool test=args.Length==1&&args[0]=="--capture-preview-self-test";
            string root=test?Path.Combine(Path.GetTempPath(),"NookCaptureTest-"+Guid.NewGuid().ToString("N"))
                            :Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Data");
            Environment.SetEnvironmentVariable("MORI_DESK_DATA",root,EnvironmentVariableTarget.Process);
            if(args.Length>0&&!test){
                if(args.Any(a=>a.StartsWith("--ocr-worker=",StringComparison.Ordinal))||
                   new[]{"--image-codec","--video-thumbnail","--pdf-text-worker","--pdf-render-worker","--svg-render"}.Contains(args[0]))
                    return Entry.Main(args);
                return 2;
            }
            try{
                Directory.CreateDirectory(root);
                return Run(root,test);
            }catch(Exception error){
                if(test)Console.Error.WriteLine(error);
                else MessageBox.Show(error.Message,"Nook · 截图体验版",MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }finally{
                if(test&&Directory.Exists(root))try{Directory.Delete(root,true);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }

        // Keep AppState's static preference initializer behind the process-local
        // data override, even with the legacy CLR's beforefieldinit optimizations.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Run(string root,bool test){
            var app=new Application {ShutdownMode=ShutdownMode.OnMainWindowClose};
            Mori.Theme.Set("light");
            string capture=Path.Combine(root,"capture");
            string library=Path.Combine(root,"Library");
            Directory.CreateDirectory(library);
            var preferences=Preferences.Load();
            preferences.TranslationProvider="offline";
            AppState.Settings=preferences;
            AppState.Pins=new PinStore(Path.Combine(capture,"pins"));
            var window=new Launcher(library);
            app.MainWindow=window;
            DeskRuntime.Notify=window.Report;
            DeskRuntime.CollectImage=window.Collect;
            if(test){
                window.Verify(root);
                window.Close();
                return 0;
            }
            window.Loaded+=(s,e)=>AppState.Pins.Restore();
            return app.Run(window);
        }

        sealed class Launcher : Window {
            readonly string library;
            readonly TextBlock status;
            readonly Button start;
            readonly DispatcherTimer watch=new DispatcherTimer();
            readonly string hint;

            internal Launcher(string folder){
                library=folder;
                Title="Nook · 截图体验版";
                WindowStartupLocation=WindowStartupLocation.CenterScreen;
                ResizeMode=ResizeMode.CanMinimize;
                Width=382;
                SizeToContent=SizeToContent.Height;
                UseLayoutRounding=true;
                Mori.Theme.Attach(this,null);
                var panel=new StackPanel{Margin=new Thickness(24,23,24,19)};
                Content=panel;
                var header=new DockPanel();
                var badge=new Border{
                    Background=Ui.Tone("AccentSoft"),CornerRadius=new CornerRadius(6),
                    Padding=new Thickness(10,4,10,4),VerticalAlignment=VerticalAlignment.Center,
                    Child=Label("离线中英互译",12,"Accent")
                };
                DockPanel.SetDock(badge,Dock.Right);
                header.Children.Add(badge);
                var title=Label("截图翻译",22,"Text");
                title.FontWeight=FontWeights.SemiBold;
                header.Children.Add(title);
                panel.Children.Add(header);
                var text=Label("框选屏幕上的文字，点工具栏里的「翻译」。",13,"Muted");
                text.Margin=new Thickness(0,8,0,20);
                panel.Children.Add(text);
                start=ActionButton("开始截图",Begin,true);
                start.IsDefault=true;
                panel.Children.Add(start);
                var actions=new Grid{Margin=new Thickness(0,10,0,16)};
                actions.ColumnDefinitions.Add(new ColumnDefinition());
                actions.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(10)});
                actions.ColumnDefinitions.Add(new ColumnDefinition());
                actions.Children.Add(ActionButton("找回贴图",RestorePins,false));
                var open=ActionButton("打开试用图库",OpenFolder,false);
                Grid.SetColumn(open,2);
                actions.Children.Add(open);
                panel.Children.Add(actions);
                hint=OfflinePacks.Installed!=null?"按 Esc 退出截图。收藏的图片会保存到试用图库。":"未找到离线翻译包，请检查体验版是否已完整解压。";
                status=Label(hint,12,"Muted");
                panel.Children.Add(status);
                watch.Tick+=(s,e)=>{
                    if(AppState.Captures.Count==0)RestoreLauncher();
                };
                Closed+=(s,e)=>{
                    watch.Stop();
                    AppState.Quitting=true;
                    AppState.CancelCapture();
                    try{AppState.Pins.PersistAll();}catch(Exception ex){AppState.Pins.LogFailure("Preview exit",ex);}
                    DeskRuntime.Stop();
                };
            }

            static TextBlock Label(string text,double size,string tone){
                return new TextBlock {Text=text,FontSize=size,Foreground=Ui.Tone(tone),TextWrapping=TextWrapping.Wrap};
            }
            static Button ActionButton(string text,Action action,bool primary){
                var button=Ui.TextButton(text,action,primary);
                button.Margin=new Thickness(0);
                button.Height=primary?46:38;
                button.FontSize=primary?15:13;
                if(primary)button.FontWeight=FontWeights.SemiBold;
                var border=new FrameworkElementFactory(typeof(Border));
                border.SetValue(Border.CornerRadiusProperty,new CornerRadius(7));
                border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
                border.SetValue(Border.BorderBrushProperty,new TemplateBindingExtension(Control.BorderBrushProperty));
                border.SetValue(Border.BorderThicknessProperty,new TemplateBindingExtension(Control.BorderThicknessProperty));
                var content=new FrameworkElementFactory(typeof(ContentPresenter));
                content.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
                content.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
                border.AppendChild(content);
                button.Template=new ControlTemplate(typeof(Button)){VisualTree=border};
                button.MouseEnter+=(s,e)=>button.Opacity=.84;
                button.MouseLeave+=(s,e)=>button.Opacity=1;
                AutomationProperties.SetName(button,text);
                return button;
            }
            void Begin(){
                if(watch.IsEnabled||AppState.Quitting)return;
                Report(hint);
                Hide();
                try{
                    AppState.BeginCapture();
                    // The capture gate posts its own dispatcher timer after Hide.
                    watch.Interval=TimeSpan.FromMilliseconds(CaptureStartGate.SettleDelayMilliseconds(false,false)+80);
                    watch.Start();
                }catch(Exception error){RestoreLauncher();Report(error.Message);}
            }
            void RestoreLauncher(){
                watch.Stop();
                if(AppState.Quitting||IsVisible)return;
                ShowActivated=false;
                Show();
                // Keep a detached text result above the launcher without changing
                // the user's active window or keyboard focus.
                var viewer=Application.Current.Windows.OfType<TextWindow>().FirstOrDefault(w=>w.IsVisible&&w.IsActive);
                if(viewer!=null)Native.SetWindowPos(new WindowInteropHelper(this).Handle,
                    new WindowInteropHelper(viewer).Handle,0,0,0,0,0x0013);
            }
            void RestorePins(){
                try{
                    if(AppState.Pins.Recover())return;
                    if(AppState.Pins.Records.Any(p=>p.Active))AppState.Pins.Restore();
                    else Report("还没有贴图。截图后点「贴图」，关闭后可在这里找回。");
                }catch(Exception error){Report(error.Message);}
            }
            void OpenFolder(){
                try{
                    Directory.CreateDirectory(library);
                    Process.Start(new ProcessStartInfo(library){UseShellExecute=true});
                }catch(Exception error){Report(error.Message);}
            }
            internal void Report(string message){
                if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(()=>Report(message)));return;}
                status.Text=message;
            }
            internal async Task<bool> Collect(BitmapSource image){
                using(var catalog=new Mori.Library(library)){
                    await ScreenshotCollector.ImportAsync(catalog,image).ConfigureAwait(false);
                }
                Report("已收藏到试用图库。原图保存在「原图」文件夹。");
                return true;
            }
            internal void Verify(string root){
                var panel=(StackPanel)Content;
                panel.Measure(new Size(Width,double.PositiveInfinity));
                panel.Arrange(new Rect(panel.DesiredSize));
                if(IsVisible||start.ActualWidth<200||watch.IsEnabled||AppState.Captures.Count!=0||
                   AppState.Hotkeys!=null||DeskRuntime.Started||AppState.Tray!=null||
                   Translation.Provider!="offline"||Entry.DataRoot!=root||
                   OfflinePacks.Folder!=Path.Combine(root,"capture","offline-translation")||
                   AppState.Pins.Folder!=Path.Combine(root,"capture","pins")||
                   library!=Path.Combine(root,"Library"))
                    throw new InvalidOperationException("体验版启动或数据隔离检查失败。");
                var image=BitmapSource.Create(16,16,96,96,PixelFormats.Bgra32,null,new byte[1024],64);
                image.Freeze();
                if(!DeskRuntime.CollectImage(image).GetAwaiter().GetResult()||
                   !Directory.EnumerateFiles(Path.Combine(library,"原图"),"*.png",SearchOption.AllDirectories).Any())
                    throw new InvalidOperationException("体验版截图入库检查失败。");
            }
        }
    }
}
