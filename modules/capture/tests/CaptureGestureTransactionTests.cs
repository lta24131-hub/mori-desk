using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QingJie;

// No native desktop, clipboard, user files, OCR or network required.
internal static class CaptureGestureTransactionTests {
    const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;

    internal static void Run(Action<bool,string> check){
        var settings=AppState.Settings;
        AppState.Settings=new Preferences {Stroke=4,TextSize=20};
        var source=BitmapSource.Create(1280,800,96,96,PixelFormats.Bgra32,null,new byte[1280*800*4],5120);
        source.Freeze();
        var snapshot=new Snapshot {Image=source,Bounds=new System.Drawing.Rectangle(-1280,-200,1280,800)};
        var window=new CaptureWindow(snapshot,null,new CaptureFeatures{SmartSelection=false});
        var surface=((Grid)window.Content).Children.OfType<ScreenshotSurface>().Single();
        var area=new Rect(0,0,640,400);
        var crop=new Rect(50,40,500,320);
        surface.Measure(area.Size);
        surface.Arrange(area);
        Func<Key,bool> ctrl=key=>window.HandleCaptureKey(key,ModifierKeys.Control);
        Func<Key,bool> tool=key=>window.HandleCaptureKey(key,ModifierKeys.None);
        try{
            check(ctrl(Key.A)&&surface.Selection==area,"Ctrl+A selects only the current monitor at its logical dimensions");
            var pixels=surface.Export(false,false);
            check(pixels.PixelWidth==1280&&pixels.PixelHeight==800,"full-screen crop exports native pixels on an offset 200% screen");
            check(ctrl(Key.A)&&ctrl(Key.Z)&&surface.Selection.IsEmpty,"repeated full-screen shortcut adds no redundant history entry");
            window.BeginPointer(crop.TopLeft);
            check(!window.BeginPointer(new Point(100,100)),"a second press cannot replace an active selection");
            window.EndPointer(crop.BottomRight);
            check(surface.Selection==crop&&!window.HasCaptureGesture,"first press owns the committed crop");

            foreach(var key in new[]{Key.R,Key.P,Key.T}){
                check(tool(key)&&ctrl(Key.Z)&&surface.Selection.IsEmpty&&window.SelectedTool=="select",
                    "undoing the last crop exits the annotation tool: "+key);
                check(window.BeginPointer(crop.TopLeft),"first drag after undo can immediately select pixels: "+key);
                window.EndPointer(crop.BottomRight);
                check(surface.Selection==crop&&!window.HasCaptureGesture,"reselecting after undo commits the new crop: "+key);
            }
            check(!window.BeginPointer(new Point(20,20),acquireMouse:()=>false)&&
                surface.Selection==crop&&!window.HasCaptureGesture,"failed mouse capture restores the crop without waiting for a release");
            tool(Key.R);
            var start=new Point(130,120);
            check(!window.BeginPointer(start,acquireMouse:()=>false)&&surface.Draft==null&&!window.HasCaptureGesture,
                "failed mouse capture rolls back the draft and lets a new drawing start immediately");
            window.BeginPointer(start,1,ModifierKeys.Shift);
            window.EndPointer(new Point(230,180));
            var square=surface.Marks.Single();
            check(square.Bounds==new Rect(130,120,100,100),"Shift draws a square rather than an arbitrary rectangle");
            tool(Key.O);
            window.BeginPointer(new Point(510,280),1,ModifierKeys.Shift);
            window.EndPointer(new Point(545,355));
            check(surface.Marks.Last().Bounds==new Rect(510,280,40,40),"a constrained circle stops at the nearest crop boundary");
            tool(Key.A);
            window.BeginPointer(new Point(260,120),1,ModifierKeys.Shift);
            window.EndPointer(new Point(380,126));
            var arrow=surface.Marks.Last();
            check(arrow.Start.Y==arrow.End.Y&&arrow.End.X>arrow.Start.X,"Shift locks a nearly horizontal arrow");
            var diagonal=CaptureWindow.ConstrainedEndpoint(new Point(100,100),new Point(180,148),crop,true);
            check(Math.Abs((diagonal.Y-100)/(diagonal.X-100)-Math.Tan(Math.PI/6))<.000001,"arrows snap to 15 degree increments");
            ctrl(Key.A);
            ctrl(Key.Z);
            check(surface.Selection==crop&&surface.Marks.First()==square&&surface.Marks.Last()==arrow,
                "returning from full screen restores the crop and existing mark identities");

            tool(Key.P);
            var point=new Point(340,220);
            window.BeginPointer(point);
            for(int i=0;i<40;i++)window.ContinuePointer(point);
            window.EndPointer(point+new Vector(32,16));
            var stroke=surface.Marks.Last();
            check(stroke.Points.Count==2,"repeated identical pointer samples do not duplicate the freehand path");
            window.BeginPointer(point);
            window.ContinuePointer(point+new Vector(28,23));
            window.CancelFromPointer();
            window.EndPointer(point+new Vector(30,32));
            check(surface.Draft==null&&surface.Marks.Last()==stroke&&!window.HasCaptureGesture,"a late release after cancellation cannot insert a draft");

            tool(Key.V);
            surface.TranslationImage=source;
            surface.ShowTranslation=true;
            surface.TranslationBounds=crop;
            window.BeginPointer(crop.TopLeft);
            window.EndPointer(crop.TopLeft);
            check(surface.ShowTranslation&&surface.TranslationImage==source,"an edge click without motion retains the translation");
            window.BeginPointer(new Point(20,20));
            window.EndPointer(new Point(20,20));
            check(surface.Selection==crop&&surface.ShowTranslation&&surface.TranslationImage==source,
                "a stray click outside the crop retains both pixels and translation");
            window.BeginPointer(crop.TopLeft);
            window.EndPointer(crop.TopLeft+new Vector(5,4));
            check(surface.TranslationImage==null&&surface.Selection!=crop,"a changed crop invalidates the prior translation");
            ctrl(Key.Z);
            check(surface.Selection==crop&&surface.Marks.Last()==stroke,"crop undo preserves the original pen stroke");
            ctrl(Key.Z);
            check(!surface.Marks.Contains(stroke),"crop taps do not get in the way of the next undo");
            ctrl(Key.Y);
            check(surface.Marks.Last()==stroke,"redo puts the restored stroke back in its original paint order");

            tool(Key.T);
            window.BeginPointer(new Point(260,280));
            var editor=(TextBox)typeof(CaptureWindow).GetField("textEditor",Private).GetValue(window);
            editor.Text="Caption";
            check(!ctrl(Key.A)&&surface.Selection==crop,"Ctrl+A remains native text selection during inline editing");
            ctrl(Key.Enter);
            var label=surface.Marks.Last();
            window.BeginPointer(new Point(label.Bounds.Left+10,label.Bounds.Top+8),2);
            ctrl(Key.Enter);
            ctrl(Key.Z);
            check(!surface.Marks.Contains(label)&&surface.Marks.Last()==stroke,"closing an unchanged caption creates no phantom edit");
        }finally{
            window.Close();
            AppState.Settings=settings;
        }
    }
}
