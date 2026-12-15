using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MoriDesk;
internal static class CanvasMemory {
 static long Live(){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();return GC.GetTotalMemory(true);}
 static string Generate(int i) {
   const int w=640,h=400;
   var pixels=new byte[w*h*4];new Random(123+i).NextBytes(pixels);
   var src=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
   var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(src));byte[] png;
   using(var ms=new MemoryStream()){enc.Save(ms);png=ms.ToArray();}
   return "data:image/png;base64,"+Convert.ToBase64String(png);
 }
 static CanvasProjectRow Generate(MatureCanvasStore m,int i){
    var doc=m.Create("Saved Canvas "+i);
    CanvasProjectThumbnail.SaveMature(m,doc,Generate(i));
    return new CanvasProjectRow{Id=doc.Id,Name=doc.Name,Updated=doc.Updated};
 }
 static void View(FreeCanvasStore s,MatureCanvasStore m,CanvasProjectRow row,int i){
    var item=CanvasProjectThumbnail.Read(s,m,row);
    var converted=new FormatConvertedBitmap(item,PixelFormats.Bgra32,null,0);
    byte[] output=new byte[item.PixelWidth*item.PixelHeight*4];converted.CopyPixels(output,item.PixelWidth*4,0);
    using(var sha=System.Security.Cryptography.SHA256.Create())
     if(i>=0)Console.WriteLine("item {0}, sha256={1}",i,Convert.ToBase64String(sha.ComputeHash(output)));
 }
 [STAThread] static void Main(string[] args){
   string profile=Path.GetFullPath(args[0]);
   if(Directory.Exists(profile))throw new IOException("Use a fresh fixture directory.");
   Directory.CreateDirectory(profile);
   Environment.SetEnvironmentVariable("MORI_DESK_DATA",profile);
   var s=new FreeCanvasStore(profile);var m=new MatureCanvasStore(profile);
   var rows=new CanvasProjectRow[10];
   for(int i=0;i<rows.Length;i++)rows[i]=Generate(m,i);
   var warm=Generate(m,229);
   View(s,m,warm,-1);CanvasProjectThumbnail.Invalidate(m.Root,warm.Id);
   long start=Live();
   for(int i=0;i<rows.Length;i++)View(s,m,rows[i],i);
   long end=Live();
   Console.WriteLine("managed live increase = {0}, decoded budget cost = {1}",end-start,CanvasProjectThumbnail.CacheBytesForTests);
   GC.KeepAlive(rows);
 }
}
