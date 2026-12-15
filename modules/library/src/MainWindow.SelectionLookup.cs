using System;
using System.Collections.Generic;

namespace Mori {
 public partial class MainWindow {
  // Metadata snapshots are replaced, never edited in place. Keep only positions
  // in the current snapshot so selection reads do not retain old Asset objects.
  Dictionary<string,int> selectionPositions;
  List<Asset> selectionIndexSource;
  Dictionary<string,int> AssetPositions(){
   if(!object.ReferenceEquals(selectionIndexSource,all)){
    var positions=new Dictionary<string,int>(all.Count,StringComparer.Ordinal);
    for(int i=0;i<all.Count;i++)positions.Add(all[i].Id,i);
    selectionPositions=positions;selectionIndexSource=all;
   }
   return selectionPositions;
  }
  List<Asset> Selected(){
   var items=new List<Asset>(Math.Min(selection.Count,all.Count));
   if(selection.Count==0)return items;
   // Large selections are cheaper in one linear pass and already in library
   // order. Small selections use the shared snapshot index, regardless of the
   // order in which the user Ctrl-clicked them.
   if(selection.Count>all.Count/8){
    foreach(var item in all)if(selection.Contains(item.Id))items.Add(item);
    return items;
   }
   var index=AssetPositions();
   if(selection.Count==1){
    foreach(string id in selection){int position;if(index.TryGetValue(id,out position))items.Add(all[position]);}
   }else{
    var positions=new List<int>(selection.Count);
    foreach(string id in selection){int position;if(index.TryGetValue(id,out position))positions.Add(position);}
    positions.Sort();foreach(int position in positions)items.Add(all[position]);
   }
   return items;
  }
  bool PruneGallerySelection(){
   if(selection.Count==0)return false;
   // Bound temporary storage by the selection, even when a search returns
   // the whole library. A match early in the list can end the scan.
   var missing=new HashSet<string>(selection,selection.Comparer);
   foreach(var asset in visible)if(missing.Remove(asset.Id)&&missing.Count==0)return false;
   if(missing.Contains(anchor))anchor="";
   selection.ExceptWith(missing);
   return true;
  }
  void ApplyGallerySelection(){
   foreach(var asset in visible){
    bool selected=selection.Contains(asset.Id);
    // Asset.Selected also serves legacy views and always raises a notification.
    // Suppress unchanged writes here instead of repainting every visible card.
    if(asset.Selected!=selected)asset.Selected=selected;
    asset.Selecting=batchSelecting;
   }
  }
 }
}
