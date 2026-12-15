using System;
using System.Windows;
using System.Windows.Input;

namespace QingJie {
    public sealed partial class CaptureWindow {
        // One press owns one operation until release, cancellation or capture loss.
        // Keyboard shortcuts, synthetic input and WPF all use this same transaction.
        enum PointerAction { Idle, NewCrop, MoveCrop, ResizeCrop, Draw, Shape, Caption }
        PointerAction pointerAction;
        bool constrainDrawing;

        void StartPointerAction(PointerAction action){
            pointerAction=action;
            dragging=true;
            moving=action==PointerAction.MoveCrop;
            selectingNew=action==PointerAction.NewCrop;
            HideTools();
            UpdateBrushCursor(down);
        }

        void ReleasePointerAction(){
            // ReleaseMouseCapture can synchronously raise LostMouseCapture.
            // Make a completed gesture inert before letting WPF dispatch that event.
            dragging=moving=selectingNew=pointerForceNew=constrainDrawing=false;
            pointerAction=PointerAction.Idle;
            resize=shapeHandle=textResize=-1;
            shapeDrag=shapeBefore=textDrag=textDragBefore=null;
            selectionBefore=null;
            surface.Draft=null;
            if(surface.IsMouseCaptured)surface.ReleaseMouseCapture();
        }

        void CancelPointerAction(){
            if(shapeDrag!=null)RestoreAnnotation(shapeDrag,shapeBefore);
            if(textDrag!=null)RestoreAnnotation(textDrag,textDragBefore);
            if(selectionBefore!=null)RestoreScene(selectionBefore);
            if(selectingNew)snap.End(Rect.Empty);
            ReleasePointerAction();
            UpdateBrushCursor(Mouse.GetPosition(surface));
            PositionTools();
            surface.InvalidateVisual();
        }

        int HitSelectionHandle(Point point){
            if(surface.Selection.IsEmpty)return -1;
            var area=surface.Selection;
            // The complete border is adjustable in every annotation tool, not
            // just its eight painted dots. Keep a narrow interior hit band so
            // drawing near an edge remains possible, even for a tiny crop.
            double corner=Math.Min(8,Math.Min(area.Width,area.Height)/4),edge=Math.Min(5,Math.Min(area.Width,area.Height)/4);
            var points=surface.Handles();int handle=-1;double closest=corner*corner;
            for(int i=0;i<points.Length;i+=2){double distance=(point-points[i]).LengthSquared;if(distance<=closest){closest=distance;handle=i;}}
            if(handle>=0)return handle;
            if(point.X<area.Left-edge||point.X>area.Right+edge||point.Y<area.Top-edge||point.Y>area.Bottom+edge)return -1;
            double left=Math.Abs(point.X-area.Left),right=Math.Abs(point.X-area.Right),top=Math.Abs(point.Y-area.Top),bottom=Math.Abs(point.Y-area.Bottom);
            double nearest=Math.Min(Math.Min(left,right),Math.Min(top,bottom));if(nearest>edge)return -1;
            return nearest==top?1:nearest==right?3:nearest==bottom?5:7;
        }
        static Cursor ResizeCursor(int handle){
            if(handle==0||handle==4)return Cursors.SizeNWSE;
            if(handle==2||handle==6)return Cursors.SizeNESW;
            return handle==1||handle==5?Cursors.SizeNS:Cursors.SizeWE;
        }

        void UpdateBrushCursor(Point point){
            Cursor cursor=null;
            int edge=ActiveSelectionHandle(point);
            if(edge>=0)cursor=ResizeCursor(edge);
            else if(textDrag!=null)cursor=textResize<0?Cursors.SizeAll:ResizeCursor(textResize);
            else if(shapeDrag!=null)cursor=MarkCursor(shapeDrag,shapeHandle);
            else if(!dragging&&!DrawOverMarks(Keyboard.Modifiers)){
                int handle;
                var mark=PickMark(point,1,out handle);
                if(mark!=null)cursor=MarkCursor(mark,handle);
            }

            bool inside=!surface.Selection.IsEmpty&&surface.Selection.Contains(point);
            bool brush=cursor==null&&inside&&tool!="select"&&tool!="text"&&(!dragging||pointerAction==PointerAction.Draw);
            if(cursor==null){
                if(tool=="select")cursor=(dragging?moving:inside)?Cursors.SizeAll:Cursors.Cross;
                else cursor=brush?Cursors.None:tool=="text"&&inside?Cursors.IBeam:Cursors.Cross;
            }
            Point? location=brush?(Point?)point:null;
            bool changed=surface.BrushPoint!=location||surface.BrushDiameter!=CurrentCaptureSize;
            if(surface.Cursor!=cursor)surface.Cursor=cursor;
            surface.BrushPoint=location;
            surface.BrushDiameter=CurrentCaptureSize;
            if(changed)surface.InvalidateVisual();
        }

        bool DrawOverMarks(ModifierKeys modifiers){
            return tool=="pen"||(tool!="select"&&(modifiers&ModifierKeys.Alt)!=0);
        }

        void Down(object sender,MouseButtonEventArgs e){
            e.Handled=BeginPointer(e.GetPosition(surface),e.ClickCount,Keyboard.Modifiers,surface.CaptureMouse);
        }
        void Move(object sender,MouseEventArgs e){
            constrainDrawing=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
            ContinuePointer(e.GetPosition(surface));
        }
        void Up(object sender,MouseButtonEventArgs e){
            constrainDrawing=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
            EndPointer(e.GetPosition(surface));
        }

        internal bool BeginPointer(Point p,int clickCount=1,ModifierKeys modifiers=ModifierKeys.None,Func<bool> acquireMouse=null){
            if(!StartPress(p,clickCount,modifiers))return false;
            // WPF may refuse mouse capture. No LostMouseCapture or mouse-up is
            // guaranteed then. Roll back before a failed press blocks all monitors.
            // Synthetic presses supply their own release and need no native mouse.
            if(dragging&&acquireMouse!=null&&!acquireMouse()){
                CancelPointerAction();
                return false;
            }
            return true;
        }

        bool StartPress(Point p,int clickCount,ModifierKeys modifiers){
            if(!CanEditCapture||dragging||!AppState.CanEnterCapture(this))return false;
            ResetStrokeWheel();
            CommitText();
            down=p;
            oldSelection=surface.Selection;
            constrainDrawing=(modifiers&ModifierKeys.Shift)!=0;
            pointerForceNew=DrawOverMarks(modifiers);
            resize=HitSelectionHandle(p);
            if(resize>=0)return BeginCropAction(PointerAction.ResizeCrop,modifiers);
            if(!pointerForceNew){
                int handle;
                var mark=PickMark(p,clickCount,out handle);
                if(mark!=null){
                    if(mark.Kind=="text")BeginCaptionAction(mark,handle,clickCount);
                    else BeginShapeAction(mark,handle);
                    return true;
                }
            }
            if(clickCount==2&&CanCompleteCaptureAt(p)){Copy();return true;}
            bool inside=!oldSelection.IsEmpty&&oldSelection.Contains(p);
            if(tool=="select")return BeginCropAction(inside?PointerAction.MoveCrop:PointerAction.NewCrop,modifiers);
            if(!inside)return false;
            SelectText(null);
            if(tool=="text"){StartText(p);return true;}
            var draft=new Annotation {
                Kind=tool,ArrowStyle=arrowStyle,Start=p,End=p,
                Width=AppState.Settings.Stroke,Color=AppState.Settings.Color
            };
            draft.Points.Add(p);
            surface.Draft=draft;
            StartPointerAction(PointerAction.Draw);
            return true;
        }

        internal void ContinuePointer(Point p){
            if(!CanEditCapture)return;
            switch(pointerAction){
                case PointerAction.Idle:
                    UpdateBrushCursor(p);UpdateSnap(p);return;
                case PointerAction.NewCrop:
                case PointerAction.MoveCrop:
                case PointerAction.ResizeCrop:
                    UpdateCropAction(p);break;
                case PointerAction.Shape:MoveSelectedShape(p);break;
                case PointerAction.Caption:MoveSelectedText(p);break;
                case PointerAction.Draw:UpdateDraft(p);break;
            }
            UpdateBrushCursor(p);
            surface.InvalidateVisual();
        }

        internal void EndPointer(Point p){
            if(!CanEditCapture||!dragging)return;
            ContinuePointer(p);
            switch(pointerAction){
                case PointerAction.Caption:FinishTextGesture();break;
                case PointerAction.Shape:FinishShapeGesture();break;
                case PointerAction.Draw:CommitDrawing();break;
                default:FinishSelectionGesture();ReleasePointerAction();break;
            }
            if(surface.Selection.IsEmpty)UpdateSnap(p);else ClearSnap();
            UpdateBrushCursor(p);
            PositionTools();
            surface.InvalidateVisual();
        }

        void UpdateDraft(Point pointer){
            var draft=surface.Draft;
            if(draft==null)return;
            var end=CaptureAnnotationGeometry.Clamp(pointer,surface.Selection);
            if(constrainDrawing&&draft.Kind!="pen"&&draft.Kind!="mosaic")
                end=ConstrainedEndpoint(draft.Start,end,surface.Selection,CaptureAnnotationGeometry.Linear(draft));
            draft.End=end;
            // Mouse-up can repeat the last move. A closed stroke still keeps its final point.
            if(draft.Kind=="pen"&&draft.Points[draft.Points.Count-1]!=end)draft.Points.Add(end);
        }

        // Shift constrains rectangles/ellipses to equal sides and lines to 15°.
        // Shorten along the snapped ray so clipping never distorts its angle.
        internal static Point ConstrainedEndpoint(Point origin,Point pointer,Rect area,bool line){
            var v=pointer-origin;
            if(v.LengthSquared==0)return origin;
            if(line){
                const double step=Math.PI/12;
                double angle=Math.Round(Math.Atan2(v.Y,v.X)/step)*step;
                v=new Vector(Math.Cos(angle),Math.Sin(angle))*v.Length;
                if(Math.Abs(v.X)<1e-8)v.X=0;
                if(Math.Abs(v.Y)<1e-8)v.Y=0;
            }else{
                double side=Math.Max(Math.Abs(v.X),Math.Abs(v.Y));
                v=new Vector(v.X<0?-side:side,v.Y<0?-side:side);
            }
            double scale=1;
            if(v.X!=0)scale=Math.Min(scale,((v.X>0?area.Right:area.Left)-origin.X)/v.X);
            if(v.Y!=0)scale=Math.Min(scale,((v.Y>0?area.Bottom:area.Top)-origin.Y)/v.Y);
            return CaptureAnnotationGeometry.Clamp(origin+v*scale,area);
        }

        void CommitDrawing(){
            var mark=surface.Draft;
            ReleasePointerAction();
            if(mark==null||!HasDrawingContent(mark))return;
            if(mark.Kind=="mosaic")surface.PrepareMosaic(mark);
            surface.Marks.Add(mark);
            last=mark;
            RecordAnnotationAdded(mark);
            if(mark.Kind!="pen")SelectMark(mark);
        }

        void Wheel(object s,MouseWheelEventArgs e) {
            e.Handled=HandleCaptureWheel(e.Delta,Keyboard.Modifiers,e.GetPosition(surface));
        }
        internal bool HandleCaptureWheel(int delta,ModifierKeys modifiers,Point point){
            if(!CanEditCapture){ResetStrokeWheel();return true;}
            if(delta==0)return false;
            if(modifiers==ModifierKeys.None&&!dragging&&surface.Selection.IsEmpty&&tool=="select"&&snapTargets!=null){
                CycleSnap(point,delta<0?1:-1);return true;
            }
            // Plain scrolling must never mutate an image. The explicit controls
            // and Control-wheel share exactly the same selected/default target.
            return AdjustStrokeWheel(delta,modifiers,point);
        }
        internal void CycleSnap(Point point,int direction){
            if(!captureFeatures.SmartSelection){ClearSnap();return;}
            UpdateSnap(point);
            if(!snap.Candidate.IsEmpty&&snapHover.Choices.Count>1)ApplySnap(snapHover.Cycle(direction));
        }
    }
}
