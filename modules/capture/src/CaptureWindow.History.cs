using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace QingJie {
    public sealed partial class CaptureWindow {
        // Each edit is either a reversible mark delta or a crop transition.
        // A missing endpoint denotes insertion/deletion. Keep the original
        // object identity so edits on either side of a deletion still apply.
        const int MaxEditHistory=100;
        sealed class AnnotationChange {
            internal Annotation Mark,Before,After;
            internal int Index;
            internal CaptureSceneState SceneBefore,SceneAfter;
        }
        readonly Stack<AnnotationChange> annotationUndo=new Stack<AnnotationChange>();
        readonly Stack<AnnotationChange> annotationRedo=new Stack<AnnotationChange>();

        static Annotation CopyAnnotation(Annotation source){
            var copy=new Annotation();
            RestoreAnnotation(copy,source);
            return copy;
        }

        static void RestoreAnnotation(Annotation mark,Annotation value){
            mark.Kind=value.Kind;
            mark.ArrowStyle=value.ArrowStyle;
            mark.Start=value.Start;
            mark.End=value.End;
            mark.Color=value.Color;
            mark.Width=value.Width;
            mark.Text=value.Text;
            mark.TextWrapWidth=value.TextWrapWidth;
            mark.Points=new List<Point>(value.Points);
            mark.Mosaic=value.Mosaic;
        }

        static bool SameAnnotation(Annotation a,Annotation b){
            return a.Kind==b.Kind&&a.ArrowStyle==b.ArrowStyle&&a.Start==b.Start&&a.End==b.End&&
                a.Color==b.Color&&a.Width==b.Width&&a.Text==b.Text&&a.TextWrapWidth==b.TextWrapWidth&&
                a.Points.SequenceEqual(b.Points);
        }

        void RememberAnnotation(Annotation mark,Annotation before,Annotation after,int index){
            RememberChange(new AnnotationChange {Mark=mark,Before=before,After=after,Index=index});
        }

        void RememberChange(AnnotationChange change){
            wheelHistory=null;
            annotationUndo.Push(change);
            if(annotationUndo.Count>MaxEditHistory){
                var newest=annotationUndo.ToArray();
                annotationUndo.Clear();
                for(int i=MaxEditHistory-1;i>=0;i--)annotationUndo.Push(newest[i]);
            }
            annotationRedo.Clear();
            redo.Clear();
            RefreshCaptureToolbarHistory();
        }

        void RecordAnnotationAdded(Annotation mark){
            RememberAnnotation(mark,null,CopyAnnotation(mark),surface.Marks.IndexOf(mark));
        }
        void RecordAnnotationEdit(Annotation mark,Annotation before){
            if(SameAnnotation(mark,before))return;
            RememberAnnotation(mark,before,CopyAnnotation(mark),surface.Marks.IndexOf(mark));
        }

        void ApplyAnnotationChange(AnnotationChange change,bool forward){
            if(change.SceneBefore!=null){
                RestoreScene(forward?change.SceneAfter:change.SceneBefore);
                return;
            }
            var value=forward?change.After:change.Before;
            if(value==null){
                surface.Marks.Remove(change.Mark);
                return;
            }
            RestoreAnnotation(change.Mark,value);
            if(!surface.Marks.Contains(change.Mark))
                surface.Marks.Insert(Math.Min(change.Index,surface.Marks.Count),change.Mark);
        }

        void StepHistory(bool forward){
            ResetStrokeWheel();
            if(dragging)CancelPointerAction();
            var from=forward?annotationRedo:annotationUndo;
            var into=forward?annotationUndo:annotationRedo;
            if(from.Count>0){
                var change=from.Peek();
                ApplyAnnotationChange(change,forward);
                into.Push(from.Pop());
            }
            SelectMark(null);
            // Empty crops have no tool strip and cannot accept an annotation.
            // The next drag must select pixels even after undoing in pen/text mode.
            if(surface.Selection.IsEmpty&&tool!="select")SetTool("select");
            else PositionTools();
            surface.InvalidateVisual();
        }

        void UndoAnnotation(){StepHistory(false);}
        void RedoAnnotation(){StepHistory(true);}
        void ClearAnnotationHistory(){
            ResetStrokeWheel();
            annotationUndo.Clear();
            annotationRedo.Clear();
            redo.Clear();
            SelectMark(null);
        }
    }
}
