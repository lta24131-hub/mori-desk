using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace QingJie {
    public sealed partial class CaptureWindow {
        // The old editor remains visible while the scrolling helper prepares.
        // Disabling buttons is presentation only: queued/routed input and direct
        // command callbacks must observe the same ownership boundary.
        internal bool CanEditCapture {get{return !closed&&!collecting&&!captureOverlaySuspended&&!scrollingPreparationUi&&scrollingCapture==null;}}

        // Ownership takes precedence over shortcuts. TextBox gets native IME,
        // selection and clipboard keys. Only Escape escapes every input mode.
        internal bool HandleCaptureKey(Key key,ModifierKeys modifiers){
            if(closed||!AppState.CanEnterCapture(this))return false;
            if(key==Key.Escape){Close();return true;}
            if(!CanEditCapture)return true;
            if(textEditor!=null)return HandleEditorKey(key,modifiers);
            if(dragging)return true;
            if(key==Key.LeftCtrl||key==Key.RightCtrl){
                UpdateSnap(Mouse.GetPosition(surface));
                return false;
            }

            bool control=modifiers==ModifierKeys.Control;
            bool shift=modifiers==ModifierKeys.Shift;
            bool plain=modifiers==ModifierKeys.None;
            if(control&&key==Key.A)return SelectCurrentScreen();
            if(control&&key==Key.Z){Undo();return true;}
            if(control&&key==Key.Y||key==Key.Z&&modifiers==(ModifierKeys.Control|ModifierKeys.Shift)){
                Redo();return true;
            }

            if(surface.Selection.IsEmpty){
                if(key!=Key.Tab||(!plain&&!shift)||!captureFeatures.SmartSelection||tool!="select"||snapTargets==null)
                    return false;
                CycleSnap(Mouse.GetPosition(surface),shift?-1:1);
                return true;
            }
            if((shift&&key==Key.F10)||(plain&&key==Key.Apps))return TryOpenCaptureMoreMenu();
            if(SelectedAnnotation!=null){
                if(plain&&key==Key.Delete){DeleteSelectedAnnotation();return true;}
                if((plain||shift)&&NudgeSelection(key,shift))return true;
            }else if(AdjustCropWithKeyboard(key,modifiers))return true;
            if(control)return HandleOutputKey(key);
            if(!plain)return false;
            if(key==Key.Enter){Copy();return true;}
            string choice=CaptureToolKey(key);
            if(choice==null||!captureFeatures.AllowsTool(choice))return false;
            SetTool(choice);
            return true;
        }

        bool HandleEditorKey(Key key,ModifierKeys modifiers){
            if(modifiers!=ModifierKeys.Control)return false;
            if(key==Key.Enter){CommitText();return true;}
            if(surface.Selection.IsEmpty||key==Key.C)return false;
            return HandleOutputKey(key);
        }

        bool HandleOutputKey(Key key){
            switch(key){
                case Key.S:Save();return true;
                case Key.C:Copy();return true;
                case Key.D:
                    if(!captureFeatures.Collect||MoriDesk.DeskRuntime.CollectImage==null)return false;
                    CollectToLibrary();return true;
                default:return false;
            }
        }

        static string CaptureToolKey(Key key){
            switch(key){
                case Key.V:return "select";
                case Key.R:return "rect";
                case Key.O:return "ellipse";
                case Key.A:return "arrow";
                case Key.L:return "line";
                case Key.P:return "pen";
                case Key.T:return "text";
                case Key.M:return "mosaic";
                default:return null;
            }
        }
        internal bool CanCompleteCaptureAt(Point point){
            return CanEditCapture&&!dragging&&textEditor==null&&tool=="select"&&!surface.Selection.IsEmpty&&surface.Selection.Contains(point)&&HitSelectionHandle(point)<0&&TopAnnotation(point)==null;
        }
        internal void CancelFromPointer(){
            if(closed||captureOverlaySuspended||!AppState.CanEnterCapture(this))return;
            // Preparing is not another editing step: do not clear the frozen
            // crop or marks while an external session still owns their copy.
            if(scrollingCapture!=null||scrollingPreparationUi){Close();return;}
            // A right click beside a caption means finish typing. Keep the text
            // selected for immediate adjustment; Undo can reverse the whole edit.
            // Escape remains the explicit one-press exit for the capture.
            if(CanEditCapture&&textEditor!=null){SetTool("select");return;}
            if(CanEditCapture)CancelCaptureStep();
        }
        static bool HasDrawingContent(Annotation mark){
            if(mark.Kind=="pen")return mark.Points.Any(point=>(point-mark.Start).LengthSquared>=4);
            return (mark.End-mark.Start).LengthSquared>=4;
        }
    }
}
