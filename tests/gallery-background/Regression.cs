using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows;
using Mori;
using MoriDesk;
internal static class GalleryRegression {
 [STAThread]static int Main(string[] args){
  string root=Path.GetFullPath(args[0]);
  if(Directory.Exists(root))throw new IOException("Use a fresh directory.");
  Directory.CreateDirectory(root);
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  int failed=0,passed=0;
  Action<bool,string> check=(ok,what)=>{if(ok)passed++;else{failed++;Console.WriteLine("FAIL "+what);}};
  // Explicit allowlist. PreviewImageTests.Run opens windows, so select only
  // SourceReplacement. No application entry point or system clipboard.
  string[] groups={"MoriDesk.MetadataRefreshCacheTests","Mori.AssetSearchTests","MoriDesk.InspectorConcurrentMetadataTests",
     "MoriDesk.InspectorDraftTests","MoriDesk.SelectionLookupTests","MoriDesk.LocalCollectionTests",
     "Mori.MediaNavigationTests","Mori.FolderBatchTests","Mori.MenuLogicTests","Mori.BookmarkPageTests",
     "MoriDesk.ParentNavigationTests","MoriDesk.OverviewVisibilityTests","MoriDesk.ClassicTests",
     "Mori.GalleryLayoutTests","Mori.ThumbnailGateTests","MoriDesk.ThumbnailBuildGateTests",
     "MoriDesk.ReferenceThumbnailFreshnessTests","Mori.PreviewViewportTests","Mori.PreviewRenderingTests",
     "Mori.PreviewImageTests","MoriDesk.PreviewPreferencesTests","MoriDesk.CanvasProjectRefreshTests","MoriDesk.HomepageRedesignTests","MoriDesk.HomepageUsabilityTests","MoriDesk.GallerySelectionStabilityTests"};
  foreach(var group in groups){
   int ok=passed,bad=failed;
   try{
    string where=Directory.CreateDirectory(Path.Combine(root,group.Substring(group.IndexOf('.')+1))).FullName;
    Environment.SetEnvironmentVariable("MORI_DESK_DATA",Path.Combine(where,"data"));
    app.ShutdownMode=ShutdownMode.OnExplicitShutdown;Entry.ClassicEnabled=false;Entry.BoardEnabled=false;Entry.InteractiveShell=false;
    BookmarkIcons.NetworkEnabled=false;ThumbnailImage.CurrentLibrary=null;new Settings{CloseToTray=false}.Save();
    using(var bitmap=new Bitmap(48,32)){using(var g=Graphics.FromImage(bitmap))g.Clear(Color.SteelBlue);bitmap.Save(Path.Combine(where,"reference-photo.png"),System.Drawing.Imaging.ImageFormat.Png);}
    var type=typeof(Entry).Assembly.GetType(group,true);
    var method=type.GetMethod(group=="Mori.PreviewImageTests"?"SourceReplacement":"Run",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
    if(method==null)throw new MissingMethodException(group);
    method.Invoke(null,method.GetParameters().Length==1?new object[]{check}:new object[]{where,check});
    if(DeskRuntime.Started)throw new Exception("unexpected service start");
   }catch(Exception error){failed++;Console.WriteLine((error.InnerException??error).ToString());}
   Console.WriteLine("{0} {1} passed, {2} failed.",group,passed-ok,failed-bad);
  }
  Console.WriteLine("Total {0} passed, {1} failed",passed,failed);return failed==0?0:1;
 }
}
