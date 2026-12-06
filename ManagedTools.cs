using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

static class ManagedTools {
  const string ShortcutDescription="Hub managed application (uvi0n)";
  static string NameOf(string name){
    if(ToolInstaller.KnownVersion(name)==null)throw new ArgumentException("Неизвестное приложение.");
    return name;
  }
  static string Full(string path){return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);}
  static bool Real(string path){
    try{return (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;}catch{return false;}
  }
  static object Call(object obj,string name,BindingFlags method,params object[] args){
    return obj.GetType().InvokeMember(name,method,null,obj,args);
  }
  static bool Ours(string root,string name,string path,bool requireFile){
    try{
      var app=Full(Path.Combine(root,"tools",NameOf(name)))+Path.DirectorySeparatorChar;
      path=Full(path);
      if(!path.StartsWith(app,StringComparison.OrdinalIgnoreCase)||(requireFile&&!Real(path)))return false;
      return ToolInstaller.OwnsEntryPath(root,name,path);
    }catch{return false;}
  }
  public static bool RecycleRemoval(string root,string name,string path){
    try{
      var parent=Path.Combine(Full(root),"removed-tools");
      path=Full(path);
      var leaf=Path.GetFileName(path);
      if(!String.Equals(Path.GetDirectoryName(path),parent,StringComparison.OrdinalIgnoreCase)||
         !System.Text.RegularExpressions.Regex.IsMatch(leaf,"\\A"+System.Text.RegularExpressions.Regex.Escape(NameOf(name))+"-[0-9a-f]{32}\\z")||
         !Real(parent)||!Real(path))return false;
      var queue=new System.Collections.Generic.Queue<string>();queue.Enqueue(path);
      int count=0;
      while(queue.Count>0){
        foreach(var child in Directory.EnumerateFileSystemEntries(queue.Dequeue())){
          var attributes=File.GetAttributes(child);
          if(++count>20000||(attributes&FileAttributes.ReparsePoint)!=0)return false;
          if((attributes&FileAttributes.Directory)!=0)queue.Enqueue(child);
        }
      }
      Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path,
        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
      return !Directory.Exists(path);
    }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
     catch(System.Security.SecurityException){return false;}catch(System.OperationCanceledException){return false;}
  }

  public static bool IsRunning(string name){
    foreach(var proc in Process.GetProcessesByName(NameOf(name)))
      using(proc){try{if(!proc.HasExited)return true;}catch{return true;}}
    return false;
  }
  public static bool Shortcut(string root,string desktop,string name,string target,bool remove,bool onlyExisting){
    var file=Path.Combine(desktop,NameOf(name)+".lnk");
    if(String.IsNullOrEmpty(desktop)||!Directory.Exists(desktop))return false;
    bool exists=File.Exists(file);
    if(!exists&&(remove||onlyExisting))return true;
    if(exists&&!Real(file))return false;
    if(!remove&&!Ours(root,name,target,true))return false;
    object shell=null,lnk=null;
    try{
      shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
      lnk=Call(shell,"CreateShortcut",BindingFlags.InvokeMethod,file);
      if(exists){
        var old=(string)Call(lnk,"TargetPath",BindingFlags.GetProperty);
        var description=(string)Call(lnk,"Description",BindingFlags.GetProperty);
        if(description!=ShortcutDescription||!Ours(root,name,old,!remove))return false;
      }
      if(remove){File.Delete(file);return true;}
      Call(lnk,"TargetPath",BindingFlags.SetProperty,Full(target));
      Call(lnk,"WorkingDirectory",BindingFlags.SetProperty,Path.GetDirectoryName(Full(target)));
      Call(lnk,"Description",BindingFlags.SetProperty,ShortcutDescription);
      Call(lnk,"Save",BindingFlags.InvokeMethod);
      return File.Exists(file);
    }finally{
      if(lnk!=null&&Marshal.IsComObject(lnk))Marshal.FinalReleaseComObject(lnk);
      if(shell!=null&&Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);
    }
  }
}