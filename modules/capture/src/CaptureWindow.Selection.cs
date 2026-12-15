using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace QingJie {
    public sealed partial class CaptureWindow {
        sealed class CaptureSceneState {
            internal Rect Selection;
            // Crop changes affect membership and geometry only. Edits to a mark are
            // separate undo entries, so a crop never clones a freehand stroke.
            internal Annotation[] Marks;
        }
        CaptureSceneState selectionBefore;
        // Crop keyboard controls use logical coordinates, like pointer editing:
        // arrows move, Shift resizes the right/bottom edge, Ctrl uses a 10-DIP step.
        // A selected mark keeps its own keyboard behavior in the annotation path.
        internal bool AdjustCropWithKeyboard(Key key,ModifierKeys modifiers){
            if(!CanEditCapture||tool!="select"||dragging||textEditor!=null||surface.EditingText!=null||SelectedAnnotation!=null||surface.Draft!=null||surface.Selection.IsEmpty)return false;
            if((modifiers&~(ModifierKeys.Control|ModifierKeys.Shift))!=0)return false;
            double step=(modifiers&ModifierKeys.Control)!=0?10:1;
            var delta=ArrowDelta(key,step);
            if(delta.LengthSquared==0)return false;
            var area=surface.Selection;
            if(area.Width<3||area.Height<3||area.Left<0||area.Top<0||area.Right>surface.ActualWidth||area.Bottom>surface.ActualHeight)return false;
            // Preserve the portion of every mark already visible in this crop.
            // Drawing bounds include thick strokes, arrowheads and text ink; a
            // coordinate-only Bounds check would still let those pixels be cut off.
            var protectedArea=VisibleAnnotationBounds(area);
            Rect adjusted;
            if((modifiers&ModifierKeys.Shift)!=0){
                double minWidth=Math.Max(3,protectedArea.IsEmpty?0:protectedArea.Right-area.Left),minHeight=Math.Max(3,protectedArea.IsEmpty?0:protectedArea.Bottom-area.Top);
                adjusted=new Rect(area.Location,new Size(Geometry.Clamp(area.Width+delta.X,minWidth,surface.ActualWidth-area.Left),Geometry.Clamp(area.Height+delta.Y,minHeight,surface.ActualHeight-area.Top)));
            }else{
                double minX=-area.Left,maxX=surface.ActualWidth-area.Right,minY=-area.Top,maxY=surface.ActualHeight-area.Bottom;
                if(!protectedArea.IsEmpty){minX=Math.Max(minX,protectedArea.Right-area.Right);maxX=Math.Min(maxX,protectedArea.Left-area.Left);minY=Math.Max(minY,protectedArea.Bottom-area.Bottom);maxY=Math.Min(maxY,protectedArea.Top-area.Top);}
                adjusted=area;adjusted.Offset(Geometry.Clamp(delta.X,minX,maxX),Geometry.Clamp(delta.Y,minY,maxY));
            }
            // Consume a valid arrow even at a boundary, without adding no-op
            // history entries or invalidating a still-correct translation.
            if(adjusted==area)return true;
            var before=CaptureScene();
            surface.Selection=adjusted;
            ClearSnap();
            ResetTranslation();
            RememberScene(before);
            PositionTools();
            surface.InvalidateVisual();
            return true;
        }
        Rect VisibleAnnotationBounds(Rect area){
            var visible=Rect.Empty;
            foreach(var mark in surface.Marks){
                var drawing=new DrawingGroup();using(var context=drawing.Open())mark.Draw(context);
                var bounds=drawing.Bounds;bounds.Intersect(area);if(!bounds.IsEmpty)visible.Union(bounds);
            }
            return visible;
        }
        int ActiveSelectionHandle(Point point){
            if(!dragging)return HitSelectionHandle(point);
            if(resize<0||resize%2!=0||oldSelection.IsEmpty||oldSelection.Width<=0||oldSelection.Height<=0)return resize;
            // The crop geometry normalizes crossed edges. Its corner cursor must
            // follow the same physical corner, not the original pressed index.
            bool left=resize==0||resize==6,top=resize==0||resize==2;
            double anchorX=left?oldSelection.Right:oldSelection.Left,anchorY=top?oldSelection.Bottom:oldSelection.Top;
            double x=Geometry.Clamp((left?oldSelection.Left:oldSelection.Right)+point.X-down.X,0,surface.ActualWidth),y=Geometry.Clamp((top?oldSelection.Top:oldSelection.Bottom)+point.Y-down.Y,0,surface.ActualHeight);
            bool currentLeft=x==anchorX?left:x<anchorX,currentTop=y==anchorY?top:y<anchorY;
            return currentTop?(currentLeft?0:2):(currentLeft?6:4);
        }
        CaptureSceneState CaptureScene(){
            return new CaptureSceneState {Selection=surface.Selection,Marks=surface.Marks.ToArray()};
        }

        void RestoreScene(CaptureSceneState scene){
            if(surface.Selection!=scene.Selection)ResetTranslation();
            surface.Selection=scene.Selection;
            surface.Marks.Clear();
            foreach(var mark in scene.Marks)surface.Marks.Add(mark);
            SelectText(null);
            last=null;
        }

        bool SelectCurrentScreen(){
            if(dragging||textEditor!=null||surface.ActualWidth<3||surface.ActualHeight<3)return false;
            var full=new Rect(0,0,surface.ActualWidth,surface.ActualHeight);
            if(surface.Selection==full)return true;
            var before=CaptureScene();
            surface.Selection=full;
            ClearSnap();
            ResetTranslation();
            SelectText(null);
            RememberScene(before);
            PositionTools();
            surface.InvalidateVisual();
            return true;
        }

        bool BeginCropAction(PointerAction action,ModifierKeys modifiers){
            selectionBefore=CaptureScene();
            SelectText(null);
            if(action==PointerAction.NewCrop){
                if(oldSelection.IsEmpty)UpdateSnap(down);else ClearSnap();
                snap.Begin(down,(modifiers&ModifierKeys.Control)!=0);
                snapHover.Clear();
                surface.HoverSelection=Rect.Empty;
                // Until the pointer crosses the drag threshold the crop still
                // owns its pixels, marks and any pending translation.
                last=null;
            }
            StartPointerAction(action);
            return true;
        }

        void UpdateCropAction(Point pointer){
            var viewport=new Rect(0,0,surface.ActualWidth,surface.ActualHeight);
            Point p=CaptureAnnotationGeometry.Clamp(pointer,viewport);
            Rect area=oldSelection;
            if(pointerAction==PointerAction.NewCrop){
                if(!snap.Move(p))return;
                surface.Marks.Clear();
                area=Geometry.FromPoints(down,p);
            }else if(pointerAction==PointerAction.MoveCrop){
                area.Offset(Geometry.Clamp(p.X-down.X,-area.Left,viewport.Right-area.Right),
                            Geometry.Clamp(p.Y-down.Y,-area.Top,viewport.Bottom-area.Bottom));
            }else{
                // Apply pointer displacement to the pressed edge. A tap within
                // the wider edge hit area must keep the original pixel bounds.
                var delta=pointer-down;
                var first=oldSelection.TopLeft;
                var second=oldSelection.BottomRight;
                if(resize==0||resize==6||resize==7)first.X+=delta.X;
                if(resize==0||resize==1||resize==2)first.Y+=delta.Y;
                if(resize==2||resize==3||resize==4)second.X+=delta.X;
                if(resize==4||resize==5||resize==6)second.Y+=delta.Y;
                area=Geometry.FromPoints(CaptureAnnotationGeometry.Clamp(first,viewport),
                                         CaptureAnnotationGeometry.Clamp(second,viewport));
            }
            if(area==surface.Selection)return;
            if(translationCancel!=null||translationJob!=null||surface.TranslationImage!=null||captureTranslatedText!=null)
                ResetTranslation();
            surface.Selection=area;
        }

        void RememberScene(CaptureSceneState before){
            if(before==null||before.Selection==surface.Selection&&before.Marks.SequenceEqual(surface.Marks))return;
            RememberChange(new AnnotationChange {SceneBefore=before,SceneAfter=CaptureScene()});
        }
        void FinishSelectionGesture(){
            if(selectingNew){
                var chosen=snap.End(surface.Selection);
                // A tap outside the crop (or an invalid drag) is not a destructive
                // "new screenshot" command. Retain pixels, marks and undo history.
                if(selectionBefore!=null&&!selectionBefore.Selection.IsEmpty&&(!snap.HasDragged||chosen.IsEmpty||chosen.Width<3||chosen.Height<3))RestoreScene(selectionBefore);
                else {surface.Selection=chosen;if(!chosen.IsEmpty&&selectionBefore!=null&&!selectionBefore.Selection.IsEmpty)surface.Marks.Clear();}
                selectingNew=false;
            }
            if(!surface.Selection.IsEmpty&&(surface.Selection.Width<3||surface.Selection.Height<3)){
                if(selectionBefore!=null&&!selectionBefore.Selection.IsEmpty)RestoreScene(selectionBefore);else surface.Selection=Rect.Empty;
            }
            if(selectionBefore!=null&&selectionBefore.Selection!=surface.Selection)ResetTranslation();
            RememberScene(selectionBefore);selectionBefore=null;
        }
        void CancelCaptureStep(){
            if(textEditor!=null){CancelText();return;}
            if(dragging){CancelPointerAction();return;}
            if(SelectedAnnotation!=null){SelectText(null);last=null;SetTool("select");return;}
            if(tool!="select"){SetTool("select");return;}
            if(!surface.Selection.IsEmpty){var before=CaptureScene();surface.Selection=Rect.Empty;surface.Marks.Clear();ResetTranslation();RememberScene(before);PositionTools();surface.InvalidateVisual();return;}
            AppState.CancelCapture();
        }
    }
}
