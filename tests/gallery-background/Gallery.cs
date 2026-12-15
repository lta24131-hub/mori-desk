using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Mori;
using MoriDesk;
internal static class GalleryProbe {
 const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
 static T Field<T>(MainWindow m,string key){return (T)typeof(MainWindow).GetField(key,Hidden).GetValue(m);}
 // One warmup followed by seven samples with the same isolated window.
 static void Measure(string name,Action sample){
  sample();var ms=new List<double>();var bytes=new List<long>();
  for(int i=0;i<7;i++){
   GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
   var clock=new Stopwatch();long before=AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
   clock.Start();sample();clock.Stop();
   bytes.Add(AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize-before);ms.Add(clock.Elapsed.TotalMilliseconds);
  }
  Console.WriteLine("{0} median {1:F2} ms, {2} allocated bytes. Samples {3}",name,ms.OrderBy(x=>x).ElementAt(3),bytes.OrderBy(x=>x).ElementAt(3),string.Join(", ",ms.Select(x=>x.ToString("F2"))));
 }
 [STAThread]static int Main(string[] args){
  string root=Path.GetFullPath(args[0]);
  if(Directory.Exists(root))throw new IOException("Use a fresh fixture directory.");
  Directory.CreateDirectory(root);
  Environment.SetEnvironmentVariable("MORI_DESK_DATA",Path.Combine(root,"settings"));
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  Entry.InteractiveShell=false;Entry.BoardEnabled=false;Entry.ClassicEnabled=true;BookmarkIcons.NetworkEnabled=false;
  AppDomain.MonitoringIsEnabled=true;
  new Settings{CloseToTray=false}.Save();
  using(var lib=new Library(Path.Combine(root,"library"))){
   lib.EnableReferenceAssets();
   lib.Db.Exec(@"WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<8000)
INSERT INTO assets(id,hash,name,path,ext,bytes,added,width,height)
SELECT printf('%032x',i),'hash-'||i,'Image '||i,'asset-'||i||'.png','.png',512,printf('%08d',i),800,600 FROM n;
WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<80)
INSERT INTO desk_local_collections(id,name) SELECT 'g'||i,'group '||i FROM n;
WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<2000)
INSERT INTO desk_refs(id,path,name,is_dir,added,collection)
SELECT 'r'||i,'X:\fixture\photo'||i||'.png','Photo '||i,0,printf('%08d',8000+i),'g'||(1+i%80) FROM n;");
   var m=new MainWindow(lib){PreviewMode=true};m.DeferDeskServices();
   try{
    var search=(TextBox)m.Window.FindName("Search");
    Action<int> verify=n=>{if(Field<List<Asset>>(m,"visible").Count!=n||m.Window.IsVisible||DeskRuntime.Started)throw new Exception("Unexpected result or service startup");};
    verify(10000);
    Measure("pictures -> videos -> pictures",()=>{m.SetSection("videos");verify(0);m.SetSection("pictures");verify(10000);});
    Measure("search 8000 matches",()=>{search.Text="Image";m.RefreshView();verify(8000);});
    m.SetSection("shortcuts");verify(0);
    Measure("80 local folder cards",()=>{m.RefreshView();verify(0);if(((WrapPanel)m.Window.FindName("LocalCollectionList")).Children.Count!=80)throw new Exception("missing cards");});
    var data=new DataObject("Mori.AssetIds",Field<List<Asset>>(m,"all").Where(a=>a.IsReference).Take(1000).Select(a=>a.Id).ToArray());
    var drag=typeof(MainWindow).GetMethod("IsCollectionDrag",Hidden);
    Measure("validate drag of 1000 shortcuts",()=>{if(!(bool)drag.Invoke(m,new object[]{data}))throw new Exception("invalid drag");});
    Measure("enter folder and back",()=>{m.OpenLocalCollection("g1");verify(25);m.OpenLocalCollection("");verify(0);});
   }finally{m.CloseForReplacement();}
  }
  return 0;
 }
}
