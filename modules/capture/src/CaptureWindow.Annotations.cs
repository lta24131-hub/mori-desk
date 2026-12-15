using System;
using System.Windows;
using System.Windows.Input;

namespace QingJie {
    public sealed partial class CaptureWindow {
        Annotation shapeDrag,shapeBefore;
        int shapeHandle=-1;
        Annotation SelectedAnnotation {get{return surface.SelectedText??surface.SelectedAnnotation;}}

        void SelectMark(Annotation mark){
            if(SelectedAnnotation!=mark)ResetStrokeWheel();
            surface.SelectedText=mark!=null&&mark.Kind=="text"?mark:null;
            surface.SelectedAnnotation=mark!=null&&mark.Kind!="text"?mark:null;
            last=mark;
            UpdateWidth();
            surface.InvalidateVisual();
        }

        void SelectShape(Annotation mark){
            SelectMark(mark);
            PositionTools();
        }

        Annotation TopAnnotation(Point point){
            if(surface.Selection.IsEmpty||!surface.Selection.Contains(point))return null;
            for(int i=surface.Marks.Count-1;i>=0;i--){
                var mark=surface.Marks[i];
                if(CaptureAnnotationGeometry.Hit(mark,point))return mark;
            }
            return null;
        }

        // Picking and cursor feedback use exactly the same z-order. A handle
        // hidden behind a newer mark cannot steal that mark's pointer-down.
        Annotation PickMark(Point point,int clicks,out int handle){
            handle=-1;
            var top=TopAnnotation(point);
            var selected=SelectedAnnotation;
            if(selected==null)return top;
            if(top!=null&&top!=selected&&surface.Marks.IndexOf(top)>surface.Marks.IndexOf(selected))return top;
            if(selected.Kind=="text"){
                if(clicks>=2&&top!=null&&top.Kind=="text")return top;
                handle=HitTextHandle(point);
                if(handle>=0)return selected;
                if(top==null&&surface.Selection.Contains(point)&&ScreenshotSurface.TextFrame(selected).Contains(point))
                    return selected;
            }else{
                handle=CaptureAnnotationGeometry.HandleAt(selected,point);
                if(handle>=0)return selected;
            }
            return top;
        }

        static Cursor MarkCursor(Annotation mark,int handle){
            if(handle<0)return Cursors.SizeAll;
            return CaptureAnnotationGeometry.Linear(mark)?Cursors.Cross:ResizeCursor(handle);
        }

        void BeginShapeAction(Annotation mark,int handle){
            SelectMark(mark);
            shapeDrag=mark;
            shapeBefore=CopyAnnotation(mark);
            shapeHandle=handle;
            StartPointerAction(PointerAction.Shape);
        }

        void MoveSelectedShape(Point point){
            if(shapeDrag==null)return;
            if(shapeHandle<0){
                CaptureAnnotationGeometry.Move(shapeDrag,shapeBefore,point-down,surface.Selection);
                return;
            }
            var delta=point-down;
            if(delta.LengthSquared==0){
                // Geometry.Resize normalizes rectangles. Merely clicking a
                // reversed rectangle must not change its orientation/history.
                RestoreAnnotation(shapeDrag,shapeBefore);
                return;
            }
            if(constrainDrawing&&CaptureAnnotationGeometry.Linear(shapeDrag)){
                Point pivot=shapeHandle==0?shapeBefore.End:shapeBefore.Start;
                Point tip=shapeHandle==0?shapeBefore.Start:shapeBefore.End;
                if(surface.Selection.Contains(pivot))
                    delta=ConstrainedEndpoint(pivot,tip+delta,surface.Selection,true)-tip;
            }
            CaptureAnnotationGeometry.Resize(shapeDrag,shapeBefore,shapeHandle,delta,surface.Selection);
        }

        void FinishShapeGesture(){
            if(shapeDrag==null)return;
            var mark=shapeDrag;
            var before=shapeBefore;
            ReleasePointerAction();
            CommitMarkMotion(mark,before);
        }

        void CommitMarkMotion(Annotation mark,Annotation before){
            if(mark.Kind=="mosaic"&&!SameAnnotation(mark,before))surface.PrepareMosaic(mark);
            RecordAnnotationEdit(mark,before);
            UpdateWidth();
        }

        void RemoveAnnotation(Annotation mark){
            int index=surface.Marks.IndexOf(mark);
            if(index<0)return;
            RememberAnnotation(mark,CopyAnnotation(mark),null,index);
            surface.Marks.RemoveAt(index);
        }

        void DeleteSelectedAnnotation(){
            var mark=SelectedAnnotation;
            if(mark==null)return;
            RemoveAnnotation(mark);
            SelectMark(null);
            PositionTools();
        }

        void ChangeStroke(double difference){
            ResetStrokeWheel();
            AdjustCaptureSize(difference,difference*5,false);
        }

        static Vector ArrowDelta(Key key,double amount){
            switch(key){
                case Key.Left:return new Vector(-amount,0);
                case Key.Right:return new Vector(amount,0);
                case Key.Up:return new Vector(0,-amount);
                case Key.Down:return new Vector(0,amount);
                default:return new Vector();
            }
        }

        bool NudgeSelection(Key key,bool large){
            if(dragging||surface.Selection.IsEmpty||SelectedAnnotation==null)return false;
            var delta=ArrowDelta(key,large?10:1);
            if(delta.LengthSquared==0)return false;
            var mark=SelectedAnnotation;
            var before=CopyAnnotation(mark);
            if(mark.Kind=="text")mark.Start=ClampTextOrigin(mark.Start+delta,mark.Bounds);
            else CaptureAnnotationGeometry.Move(mark,before,delta,surface.Selection);
            CommitMarkMotion(mark,before);
            PositionTools();
            surface.InvalidateVisual();
            return true;
        }
    }
}
