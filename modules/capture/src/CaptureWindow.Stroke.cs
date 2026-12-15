using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace QingJie {
    public sealed partial class CaptureWindow {
        readonly DispatcherTimer strokeSaveTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(300)};
        Preferences pendingStrokeSettings;
        object wheelTarget;
        string wheelKind;
        bool wheelFine;
        int wheelRemainder,wheelTick;
        AnnotationChange wheelHistory;

        double CurrentCaptureSize {
            get{
                if(textEditor!=null)return textEditor.FontSize;
                if(surface.SelectedText!=null)return surface.SelectedText.TextFontSize;
                if(surface.SelectedAnnotation!=null)return surface.SelectedAnnotation.Width;
                return tool=="text"?AppState.Settings.TextSize:AppState.Settings.Stroke;
            }
        }

        void ResetStrokeWheel(){
            wheelTarget=null;
            wheelKind=null;
            wheelRemainder=0;
            wheelHistory=null;
        }
        void QueueStrokeSettings(){
            if(pendingStrokeSettings!=null&&pendingStrokeSettings!=AppState.Settings)FlushStrokeSettings();
            pendingStrokeSettings=AppState.Settings;
            strokeSaveTimer.Stop();
            strokeSaveTimer.Start();
        }
        void FlushStrokeSettings(){
            strokeSaveTimer.Stop();
            var settings=pendingStrokeSettings;
            pendingStrokeSettings=null;
            if(settings!=null)settings.Save();
        }

        // A scroll burst belongs to one specific editor, mark or tool default.
        // Keep touchpad fractions local to that target, even on modifier changes.
        int AccumulateWheel(object target,string kind,bool fine,int delta){
            int tick=Environment.TickCount;
            if(target!=wheelTarget||kind!=wheelKind||fine!=wheelFine||
               unchecked((uint)(tick-wheelTick))>600||
               wheelRemainder!=0&&Math.Sign(wheelRemainder)!=Math.Sign(delta))ResetStrokeWheel();
            wheelTarget=target;
            wheelKind=kind;
            wheelFine=fine;
            wheelTick=tick;
            long total=(long)wheelRemainder+delta;
            wheelRemainder=(int)(total%120);
            return (int)(total/120);
        }

        bool AdjustStrokeWheel(int delta,ModifierKeys modifiers,Point point){
            bool fine=modifiers==(ModifierKeys.Control|ModifierKeys.Shift);
            if((modifiers!=ModifierKeys.Control&&!fine)||surface.Selection.IsEmpty||!HasCaptureProperties||
               (dragging&&pointerAction!=PointerAction.Draw)){
                ResetStrokeWheel();
                return false;
            }
            object target=(object)textEditor??SelectedAnnotation??(object)AppState.Settings;
            bool text=CapturePropertyKind=="text";
            int steps=AccumulateWheel(target,CapturePropertyKind,fine,delta);
            if(steps!=0)AdjustCaptureSize(steps*(fine?.5:1),steps*(fine?1:2),true);
            double size=CurrentCaptureSize;
            string limit=size<=(text?16:1)?" · 最小":size>=(text?250:25)?" · 最大":"";
            surface.SizeHintPoint=point;
            surface.SizeHint=(text?"字号 ":"粗细 ")+size.ToString("0.#")+limit;
            surface.ShowBrushSize=true;
            cursorLabelTimer.Stop();
            cursorLabelTimer.Start();
            UpdateBrushCursor(point);
            surface.InvalidateVisual();
            return true;
        }

        bool CanMergeStrokeEdit(Annotation mark){
            return wheelHistory!=null&&wheelHistory.Mark==mark&&annotationUndo.Count>0&&
                ReferenceEquals(annotationUndo.Peek(),wheelHistory);
        }

        void RecordStrokeEdit(Annotation mark,Annotation before,bool wheel){
            if(!wheel||!CanMergeStrokeEdit(mark)){
                RecordAnnotationEdit(mark,before);
                if(wheel&&annotationUndo.Count>0)wheelHistory=annotationUndo.Peek();
                return;
            }
            // Merge only the changed properties, never recopy a long pen path.
            wheelHistory.After.Width=mark.Width;
            wheelHistory.After.Start=mark.Start;
            if(SameAnnotation(wheelHistory.Before,wheelHistory.After)){
                annotationUndo.Pop();
                wheelHistory=null;
            }
            annotationRedo.Clear();
            redo.Clear();
            RefreshCaptureToolbarHistory();
        }

        void AdjustCaptureSize(double strokeDelta,double textDelta,bool wheel){
            if(!CanEditCapture||CapturePropertyKind=="mosaic")return;
            bool text=CapturePropertyKind=="text";
            double original=CurrentCaptureSize;
            double value=Geometry.Clamp(original+(text?textDelta:strokeDelta),text?16:1,text?250:25);
            if(value==original)return;
            var mark=SelectedAnnotation;
            if(textEditor!=null){
                textEditor.FontSize=value;
                UpdateTextEditorPlacement();
            }else if(mark!=null){
                var before=wheel&&CanMergeStrokeEdit(mark)?null:CopyAnnotation(mark);
                mark.Width=text?value/5:value;
                if(text)mark.Start=ClampTextOrigin(mark.Start,mark.Bounds);
                RecordStrokeEdit(mark,before,wheel);
            }else{
                if(text)AppState.Settings.TextSize=value;
                else AppState.Settings.Stroke=value;
                if(surface.Draft!=null)surface.Draft.Width=value;
                QueueStrokeSettings();
            }
            UpdateWidth();
            surface.InvalidateVisual();
        }
    }
}
