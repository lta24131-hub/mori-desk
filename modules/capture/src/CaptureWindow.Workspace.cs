using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace QingJie {
    public sealed partial class CaptureWindow {
        // Keep the icon and hit target stable when the caption changes.
        // No other command shifts under the pointer on a stage transition.
        static readonly DependencyProperty ActionTitleProperty=DependencyProperty.RegisterAttached(
            "ActionTitle",typeof(string),typeof(CaptureWindow),new PropertyMetadata(""));
        static Button Captioned(Button button,string title){
            button.Width=70;
            button.SetValue(ActionTitleProperty,title);
            var tile=new FrameworkElementFactory(typeof(Border));
            tile.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
            tile.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
            var contents=new FrameworkElementFactory(typeof(StackPanel));
            contents.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            contents.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            contents.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            var icon=new FrameworkElementFactory(typeof(ContentPresenter));
            icon.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            contents.AppendChild(icon);
            var text=new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            text.SetValue(FrameworkElement.MarginProperty,new Thickness(4,0,0,0));
            text.SetValue(TextBlock.FontSizeProperty,12.0);
            text.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
            text.SetBinding(TextBlock.TextProperty,new Binding {Path=new PropertyPath(ActionTitleProperty),RelativeSource=RelativeSource.TemplatedParent});
            contents.AppendChild(text);
            tile.AppendChild(contents);
            button.Template=new ControlTemplate(typeof(Button)){VisualTree=tile};
            return button;
        }
        void BuildWorkspace(){
            Ui.Theme(widthLabel,TextBlock.ForegroundProperty,"Text");
            Ui.Theme(translationStatus,TextBlock.ForegroundProperty,"Text");
            Ui.Theme(translationStatus,TextBlock.BackgroundProperty,"Surface");
            translationStatus.Cursor=Cursors.Arrow;
            translationStatus.Padding=new Thickness(13,8,13,8);
            translationStatus.FontSize=13;
            translationStatus.LineHeight=21;
            translationStatus.SizeChanged+=(sender,args)=>{
                translationStatus.Clip=new RectangleGeometry(new Rect(args.NewSize),9,9);
            };
            System.Windows.Automation.AutomationProperties.SetName(translationStatus,"截图操作反馈");
            overlay.Children.Add(translationStatus);
            AddTool("rect","矩形 · R · Shift 画正方形");
            AddTool("ellipse","椭圆 · O · Shift 画正圆");
            AddTool("arrow","箭头 A / 直线 L · Shift 每 15° 对齐");
            AddTool("pen","画笔 · P · Ctrl+滚轮调粗细");
            AddTool("text","文字 · T · 双击已有文字编辑");
            AddTool("mosaic","马赛克 · M");
            captureUndoButton=CaptureAction("Undo",Ui.Tool("undo","撤销 · Ctrl+Z",Undo));
            toolbar.Children.Add(captureUndoButton);
            if(captureFeatures.Translation){
                translateButton=CaptureAction("Translate",Captioned(Ui.Tool("translate","翻译选区",()=>ReadText(true)),"翻译"));
                System.Windows.Automation.AutomationProperties.SetAcceleratorKey(translateButton,"Ctrl+T");
                toolbar.Children.Add(translateButton);
            }
            toolbar.Children.Add(CreateCaptureMoreButton());
            toolbar.Children.Add(CaptureAction("Save",Ui.Tool("save","保存 · Ctrl+S",Save)));
            if(captureFeatures.Pin)toolbar.Children.Add(CapturePinButton());
            toolbar.Children.Add(CaptureAction("Cancel",Ui.Tool("close","退出截图 · Esc 立即退出 · 右键逐步返回",AppState.CancelCapture)));
            toolbar.Children.Add(CaptureAction("Copy",Ui.Tool("done","复制并完成 · Enter / Ctrl+C",Copy)));
            if(captureFeatures.HasAnnotations)BuildPropertyStrip();
        }
        void BuildPropertyStrip(){
            if(captureFeatures.Lines){
                properties.Children.Add(lineModes);
                foreach(string kind in new[]{"arrowFilled","arrow","arrowDouble","line"}){
                    string choice=kind;
                    var button=Ui.Tool(kind,CaptureLineTitle(kind),()=>SetCaptureLineMode(choice),28);
                    button.Name="LineMode_"+kind;
                    lineModeButtons[kind]=button;
                    lineModes.Children.Add(button);
                }
                Ui.Separator(lineModes);
            }
            foreach(string color in new[]{"#EF4444","#F2B01E","#07A56B","#3478F6","#222222","#FFFFFF"})
                properties.Children.Add(CaptureColorButton(color));
            properties.Children.Add(CaptureSizeButton(false));
            properties.Children.Add(widthLabel);
            properties.Children.Add(CaptureSizeButton(true));
            UpdateWidth();
        }
    }
}
