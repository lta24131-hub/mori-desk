namespace Mori {
 public partial class MainWindow {
  bool metadataLoaded,metadataReloadRequired,resettingGalleryFilters;
  string snapshotDataVersion,snapshotLocalChanges;
  // Mutations, explicit refresh and external changes keep the existing entry
  // point. Mark invalidation before the draft guard, so a postponed import is
  // still loaded when the user resumes with a search-only refresh.
  void Refresh(bool inspector){metadataReloadRequired=true;RefreshCore(inspector);}
  internal void RefreshView(){RefreshCore(false);}
  void RefreshNavigation(){RefreshCore(true);}
  // Navigation can discover a commit before the 3-second timer. Acknowledge
  // it once so that the next tick cannot erase subsequent undo history.
  bool ObserveExternalVersion(string next){
   bool changed=dataVersion!=""&&next!=dataVersion;
   if(changed)history.Clear();
   dataVersion=next;
   return changed;
  }
  void PollLibraryChanges(){
   CheckLibraryRoute();if(busy)return;
   if(tray!=null&&(!Window.IsVisible||Window.WindowState==System.Windows.WindowState.Minimized)){SuspendBackground();return;}
   if(!ObserveExternalVersion(library.Db.Query("PRAGMA data_version")[0]["data_version"]))return;
   if(canvasProjectsMode)RefreshCanvasProjects();
   else if(boardMode)boardPage.Refresh();
   else if(referenceMode)referencePage.Refresh();
   else{ReloadFolders();Refresh(false);if(!refreshDeferred)Status("已同步浏览器收藏");}
  }
  bool SnapshotIsCurrent(out string external,out string local){
   // data_version covers other connections, total_changes() covers writes
   // on this one. Sample before All(): a racing write must never label an
   // older list with a newer version. The next navigation rechecks both.
   var versions=library.Db.Query("PRAGMA data_version; SELECT total_changes() AS local_changes");
   external=versions[0]["data_version"];local=versions[1]["local_changes"];
   return metadataLoaded&&external==snapshotDataVersion&&local==snapshotLocalChanges;
  }
  bool LoadMetadataForRefresh(bool checkChanges){
   bool canReuse=metadataLoaded&&!metadataReloadRequired;
   if(canReuse&&!checkChanges)return false;
   string external,local;
   if(SnapshotIsCurrent(out external,out local)&&canReuse)return false;
   metadataReloadRequired=true;
   var loaded=library.All();
   all=loaded;selectionPositions=null;selectionIndexSource=null;
   snapshotDataVersion=external;snapshotLocalChanges=local;
   // Also detect an import between window construction and the first timer tick.
   if(ObserveExternalVersion(external))ReloadFolders();
   metadataLoaded=true;metadataReloadRequired=false;
   return true;
  }
  void ResetGalleryFilters(bool keepSearch=false){
   // Both controls normally trigger refreshes. The caller refreshes once,
   // after the destination and all its filters have been set.
   resettingGalleryFilters=true;
   try{
    similarId=colorId="";
    if(!keepSearch)T("Search").Clear();
    Find<System.Windows.Controls.ComboBox>("MediaFilter").SelectedIndex=0;
   }finally{searchTimer.Stop();resettingGalleryFilters=false;}
  }
 }
}
