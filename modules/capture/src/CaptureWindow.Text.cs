using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QingJie {
    public sealed partial class CaptureWindow {
        Annotation editingText,textDrag,textDragBefore;
        Point textInsertionPoint;
        string textEditorColor;
        int textResize=-1;
        Rect oldTextBounds,oldTextFrame;

        void ClearTextState(){
            ReleasePointerAction();
            if(textEditor!=null)RemoveTextEditor();
            ClearAnnotationHistory();
        }

        void SelectText(Annotation mark){SelectMark(mark);}

        int HitTextHandle(Point point){
            if(surface.SelectedText==null)return -1;
            var bounds=ScreenshotSurface.TextFrame(surface.SelectedText);var handles=ScreenshotSurface.Handles(bounds);int found=-1;
            // Always leave a draggable interior, even for a narrow "i" or ".".
            // Otherwise the eight generous handle targets swallow the entire label.
            var interior=bounds;interior.Inflate(-Math.Min(4,bounds.Width/4),-Math.Min(4,bounds.Height/4));if(interior.Contains(point))return -1;
            double closest=81;
            for(int i=0;i<handles.Length;i++){double distance=(handles[i]-point).LengthSquared;if(distance<closest){closest=distance;found=i;}}
            return found;
        }

        void BeginCaptionAction(Annotation mark,int handle,int clicks){
            SelectMark(mark);
            if(clicks>=2&&handle<0){
                StartText(mark.Start,mark);
                return;
            }
            textDrag=mark;
            textDragBefore=CopyAnnotation(mark);
            oldTextBounds=mark.Bounds;
            oldTextFrame=ScreenshotSurface.TextFrame(mark);
            textResize=handle;
            StartPointerAction(PointerAction.Caption);
        }

        Point ClampTextOrigin(Point point,Rect bounds){
            var area=surface.Selection;
            return new Point(Geometry.Clamp(point.X,area.Left,Math.Max(area.Left,area.Right-bounds.Width)),Geometry.Clamp(point.Y,area.Top,Math.Max(area.Top,area.Bottom-bounds.Height)));
        }
        void MoveSelectedText(Point point){
            // Always recompute from the original pointer origin. Ignoring the
            // last one-pixel return after a larger move leaves the text stranded
            // at an earlier position instead of following the actual pointer.
            if(textDrag==null)return;
            if(textResize<0){textDrag.Start=ClampTextOrigin(textDragBefore.Start+(point-down),oldTextBounds);return;}
            if(point==down){RestoreAnnotation(textDrag,textDragBefore);UpdateWidth();return;}
            bool left=textResize==0||textResize==6||textResize==7,right=textResize==2||textResize==3||textResize==4;
            bool top=textResize==0||textResize==1||textResize==2,bottom=textResize==4||textResize==5||textResize==6;
            // Project a corner gesture onto its original diagonal instead of
            // taking the larger axis ratio. A long one-line caption must not
            // double in size because the pointer moved one line-height down.
            // Edge handles use one axis and keep the perpendicular center fixed.
            var axis=new Vector(left?-oldTextFrame.Width:right?oldTextFrame.Width:0,top?-oldTextFrame.Height:bottom?oldTextFrame.Height:0);
            double ratio=1+Vector.Multiply(point-down,axis)/axis.LengthSquared;
            if(Math.Abs(ratio-1)<.000000000001){RestoreAnnotation(textDrag,textDragBefore);UpdateWidth();return;}
            double size=textDragBefore.TextFontSize;
            var area=surface.Selection;double centerX=oldTextBounds.Left+oldTextBounds.Width/2,centerY=oldTextBounds.Top+oldTextBounds.Height/2;
            double roomX=left?oldTextBounds.Right-area.Left:right?area.Right-oldTextBounds.Left:2*Math.Min(centerX-area.Left,area.Right-centerX);
            double roomY=top?oldTextBounds.Bottom-area.Top:bottom?area.Bottom-oldTextBounds.Top:2*Math.Min(centerY-area.Top,area.Bottom-centerY);
            double smallest=16/size,largest=Math.Min(250/size,Math.Min(roomX/oldTextBounds.Width,roomY/oldTextBounds.Height));
            // Never slide the whole caption away from the fixed opposite corner
            // to make it fit. Stop scaling at the remaining space instead.
            if(largest<smallest){RestoreAnnotation(textDrag,textDragBefore);UpdateWidth();return;}
            ratio=Geometry.Clamp(ratio,smallest,largest);
            var resized=ApplyTextResize(ratio,left,right,top,bottom);
            if(!TextResizeFits(resized,area)){
                // FormattedText rounds glyph metrics and wrapped line breaks.
                // Check measured geometry, not only an ideal proportional size.
                // The original anchor stays fixed throughout this correction.
                double low=smallest,high=ratio;
                if(!TextResizeFits(ApplyTextResize(low,left,right,top,bottom),area)){RestoreAnnotation(textDrag,textDragBefore);UpdateWidth();return;}
                for(int i=0;i<20;i++){double middle=(low+high)/2;if(TextResizeFits(ApplyTextResize(middle,left,right,top,bottom),area))low=middle;else high=middle;}
                ApplyTextResize(low,left,right,top,bottom);
            }
            UpdateWidth();
        }
        Rect ApplyTextResize(double ratio,bool left,bool right,bool top,bool bottom){
            textDrag.Width=textDragBefore.TextFontSize*ratio/5;
            // Scale font and wrap width together. Clamping the wrap independently
            // would unexpectedly add lines and break the pointer's aspect ratio.
            textDrag.TextWrapWidth=textDragBefore.TextWrapWidth>0?textDragBefore.TextWrapWidth*ratio:textDragBefore.TextWrapWidth;
            var measured=textDrag.Bounds;
            double x=left?oldTextBounds.Right-measured.Width:right?oldTextBounds.Left:oldTextBounds.Left+(oldTextBounds.Width-measured.Width)/2;
            double y=top?oldTextBounds.Bottom-measured.Height:bottom?oldTextBounds.Top:oldTextBounds.Top+(oldTextBounds.Height-measured.Height)/2;
            textDrag.Start=new Point(x,y);
            return new Rect(textDrag.Start,measured.Size);
        }
        static bool TextResizeFits(Rect bounds,Rect area){return bounds.Left>=area.Left-.001&&bounds.Top>=area.Top-.001&&bounds.Right<=area.Right+.001&&bounds.Bottom<=area.Bottom+.001;}
        void FinishTextGesture(){
            if(textDrag==null)return;
            var mark=textDrag;
            var before=textDragBefore;
            ReleasePointerAction();
            CommitMarkMotion(mark,before);
        }
        void StartText(Point point){StartText(point,null);}
        // WPF's native TextBoxView reserves two DIPs on each side of its text for the caret.
        const double TextCaretGutter=2;
        void StartText(Point point,Annotation mark){
            editingText=mark;textInsertionPoint=point;textEditorColor=mark!=null?mark.Color:AppState.Settings.Color;
            surface.EditingText=mark;SelectText(mark);
            double available=Math.Max(1,surface.Selection.Right-point.X),wrap=mark!=null&&mark.TextWrapWidth>0?Math.Min(mark.TextWrapWidth,available):available;
            double limit=wrap+2*TextCaretGutter;
            // Keep the native text host for caret navigation, selection, clipboard and IME.
            // The normal system text box template can paint a background or focus border.
            var host=new FrameworkElementFactory(typeof(ScrollViewer),"PART_ContentHost");
            host.SetValue(Control.BackgroundProperty,Brushes.Transparent);
            host.SetValue(UIElement.FocusableProperty,false);
            var caret=new LinearGradientBrush {StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
            caret.GradientStops.Add(new GradientStop(Colors.White,.2));
            caret.GradientStops.Add(new GradientStop(Colors.Black,.2));
            caret.GradientStops.Add(new GradientStop(Colors.Black,.8));
            caret.GradientStops.Add(new GradientStop(Colors.White,.8));
            caret.Freeze();
            textEditor=new TextBox {
                Name="CaptureTextEditor",Text=mark!=null?mark.Text:"",
                MinWidth=Math.Min(12,limit),MaxWidth=limit,MaxHeight=Math.Max(1,surface.Selection.Height),
                FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=mark!=null?mark.TextFontSize:AppState.Settings.TextSize,
                Foreground=Ui.Brush(textEditorColor),Background=Brushes.Transparent,CaretBrush=caret,Cursor=Cursors.IBeam,
                Padding=new Thickness(0),BorderThickness=new Thickness(0),FocusVisualStyle=null,
                Template=new ControlTemplate(typeof(TextBox)){VisualTree=host},VerticalContentAlignment=VerticalAlignment.Top,
                AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Hidden
            };
            textEditor.Language=System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentUICulture.IetfLanguageTag);
            textEditor.Tag=wrap;
            textEditor.PreviewMouseWheel+=(s,e)=>{e.Handled=HandleCaptureWheel(e.Delta,Keyboard.Modifiers,e.GetPosition(surface));};
            textEditor.TextChanged+=(s,e)=>UpdateTextEditorPlacement();textEditor.SizeChanged+=(s,e)=>UpdateTextEditorPlacement();
            Canvas.SetLeft(textEditor,point.X-TextCaretGutter);Canvas.SetTop(textEditor,point.Y);
            overlay.Children.Add(textEditor);textEditor.Focus();textEditor.CaretIndex=textEditor.Text.Length;UpdateWidth();surface.InvalidateVisual();
        }
        void UpdateTextEditorPlacement(){
            if(textEditor==null||surface.Selection.IsEmpty)return;
            // The live editor may grow upward near the bottom edge. Its final
            // annotation uses this same visible origin and exact wrap width.
            double height=Math.Max(textEditor.FontSize*1.3,textEditor.ActualHeight);
            double y=Geometry.Clamp(textInsertionPoint.Y,surface.Selection.Top,Math.Max(surface.Selection.Top,surface.Selection.Bottom-height));
            Canvas.SetTop(textEditor,y);
        }

        void RemoveTextEditor(){
            var editor=textEditor;
            textEditor=null;
            editingText=null;
            surface.EditingText=null;
            overlay.Children.Remove(editor);
            if(!closed)Focus();
        }

        void CommitText(){
            if(textEditor==null)return;
            var mark=editingText;
            if(string.IsNullOrWhiteSpace(textEditor.Text)){
                if(mark!=null)RemoveAnnotation(mark);
                mark=null;
            }else if(mark==null||mark.Text!=textEditor.Text||mark.Color!=textEditorColor||
                     Math.Abs(mark.TextFontSize-textEditor.FontSize)>.001){
                // Reopening and closing a label without typing must not move it
                // or change its wrapping if the crop has since been adjusted.
                var before=mark==null?null:CopyAnnotation(mark);
                if(mark==null)mark=new Annotation {Kind="text"};
                mark.Text=textEditor.Text;
                mark.Start=new Point(textInsertionPoint.X,Canvas.GetTop(textEditor));
                mark.Width=textEditor.FontSize/5;
                mark.Color=textEditorColor;
                mark.TextWrapWidth=(double)textEditor.Tag;
                mark.Start=ClampTextOrigin(mark.Start,mark.Bounds);
                if(before==null){
                    surface.Marks.Add(mark);
                    RecordAnnotationAdded(mark);
                }else RecordAnnotationEdit(mark,before);
            }
            RemoveTextEditor();
            SelectMark(mark);
            PositionTools();
            ValidateCaptureTextBounds();
        }

        internal bool ValidateCaptureTextBounds(){
            if(surface.Selection.IsEmpty)return true;
            foreach(var mark in surface.Marks){if(mark.Kind!="text")continue;var bounds=mark.Bounds;var area=surface.Selection;area.Inflate(.5,.5);if(!area.Contains(bounds)){TranslationStatus("文字超出选区，请扩大选区或缩小字号后再完成。");return false;}}
            if(translationStatus.Text=="文字超出选区，请扩大选区或缩小字号后再完成。"){translationStatus.Text="";translationStatus.Visibility=Visibility.Collapsed;PositionTools();}
            return true;
        }

        void CancelText(){
            if(textEditor==null)return;
            var mark=editingText;
            RemoveTextEditor();
            SelectMark(mark);
            PositionTools();
        }

        void ApplyAnnotationColor(string color){
            if(!CanEditCapture)return;
            ResetStrokeWheel();
            if(textEditor!=null){
                textEditorColor=color;
                textEditor.Foreground=Ui.Brush(color);
            }else if(SelectedAnnotation!=null){
                var mark=SelectedAnnotation;
                if(mark.Color==color)return;
                var before=CopyAnnotation(mark);
                mark.Color=color;
                RecordAnnotationEdit(mark,before);
            }else{
                AppState.Settings.Color=color;
                QueueStrokeSettings();
            }
            UpdateCapturePropertyPresentation();
            surface.InvalidateVisual();
        }

        void ChangeSelectedTextSize(double difference){
            if(surface.SelectedText!=null)AdjustCaptureSize(0,difference,false);
        }
    }
}
