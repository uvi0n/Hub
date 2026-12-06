using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;

sealed class ToolEntry {
  public readonly string Name, Subtitle, Glyph, Accent, Repo;
  public readonly bool Extension;
  public string Target, VersionLabel;
  public Version Version;
  public bool Managed;
  public ToolEntry(string name,string subtitle,string glyph,string accent,string repo,bool extension=false){
    Name=name;Subtitle=subtitle;Glyph=glyph;Accent=accent;Repo=repo;Extension=extension;
  }
  public string ReleasePage{get{return Repo==null?null:"https://github.com/uvi0n/"+Repo+"/releases";}}
  public bool Available{get{return Target!=null;}}
}
sealed class ExternalProject {
  public readonly string Name, Subtitle, Url;
  public ExternalProject(string name,string subtitle,string url){Name=name;Subtitle=subtitle;Url=url;}
}
static class Catalog {
  public static ExternalProject[] External(){
    return new[]{
      new ExternalProject("zapret-discord-youtube","Проект Flowseal для Discord и YouTube","https://github.com/Flowseal/zapret-discord-youtube"),
      new ExternalProject("tg-ws-proxy","Прокси для Telegram от Flowseal","https://github.com/Flowseal/tg-ws-proxy")
    };
  }
  public static bool Matches(ExternalProject entry,string[] terms){
    var contents=Fold(entry.Name+" "+entry.Subtitle);
    return terms.All(t=>contents.IndexOf(t,StringComparison.Ordinal)>=0);
  }

  static readonly Dictionary<string,string> Aliases=new Dictionary<string,string>(StringComparer.Ordinal){
    {"Slot","слот виджеты обои wallpaper widgets часы календарь музыка плеер рабочий стол"},
    {"Sync","синк айфон iphone ipad айпад android андроид телефон зеркалирование трансляция airplay usb type-c"},
    {"Link","линк linc anydesk энидеск удалёнка удаленка дистанционно помощь управление"},
    {"View","вью float ютуб ютьюб youtube дота dota видео браузер pip picture картинка поверх окно"},
    {"Blink","блинк файлы передача обмен file файл поделиться share отправка"},
    {"Preset","steam counter strike counter-strike дота кс2 конфиг пресет"},
    {"Mix","микс микшер звук громкость volume audio spotify спотифай дискорд discord наушники"}
  };
  static readonly char[] Separators={' ', '\t', '\r', '\n', ',', ';', '/', '\\'};
  static string Fold(string s){return (s??"").ToLowerInvariant().Replace('ё','е');}
  public static string[] Terms(string query){
    return Fold(query).Split(Separators,StringSplitOptions.RemoveEmptyEntries).Distinct().Take(14).ToArray();
  }
  public static bool Matches(ToolEntry entry,string[] terms){
    if(terms.Length==0)return true;
    string alias;Aliases.TryGetValue(entry.Name,out alias);
    string contents=Fold(entry.Name+" "+entry.Subtitle+" "+alias);
    return terms.All(t=>contents.IndexOf(t,StringComparison.Ordinal)>=0);
  }
  static bool Flagged(string name,Version v){return name=="Slot"&&v==new Version(1,3,36,0);}
  public static bool AvailableUpdate(ToolEntry tool,Version latest){
    return latest!=null&&!Flagged(tool.Name,latest)&&tool.Available&&tool.Version!=null&&latest>tool.Version;
  }
  public static string ReleaseStatus(ToolEntry tool,Version latest){
    if(latest==null)return "GitHub недоступен";
    if(Flagged(tool.Name,latest))return "релиз на проверке";
    if(!tool.Available||tool.Version==null)return "релиз "+Pretty(latest);
    return latest>tool.Version?"есть обновление "+Pretty(latest):latest<tool.Version?"у тебя новее":"актуально";
  }
  static Version BlinkVersion(string path){
    var folder=Path.GetDirectoryName(path);
    var label=Parse(LimitText(Path.Combine(folder,"version.txt"),100));
    if(label!=null&&Real(Path.Combine(folder,"builds",Pretty(label),"Blink.exe"),false))return label;
    return VersionOf(path);
  }

  static bool Real(string path,bool directory){
    if(String.IsNullOrEmpty(path)||path.StartsWith(@"\\",StringComparison.Ordinal))return false;
    try{return (directory?Directory.Exists(path):File.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;}catch{return false;}
  }
  static string First(params string[] candidates){return candidates.FirstOrDefault(x=>Real(x,false));}
  static Version VersionOf(string path){
    try{var v=FileVersionInfo.GetVersionInfo(path);var n=new Version(v.FileMajorPart,v.FileMinorPart,v.FileBuildPart,v.FilePrivatePart);return n.Major==0&&n.Minor==0&&n.Build==0&&n.Revision==0?null:n;}
    catch{return null;}
  }
  static string LimitText(string file,int max) {
    if(!Real(file,false))return null;
    try{
      using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){
        if(f.Length>max)return null;
        using(var reader=new StreamReader(f,Encoding.UTF8,true,1024,false))return reader.ReadToEnd();
      }
    }catch{return null;}
  }
  static Dictionary<string,object> Json(string text){
    try{return text==null?null:new JavaScriptSerializer {MaxJsonLength=65536, RecursionLimit=12}.Deserialize<Dictionary<string,object>>(text);}
    catch{return null;}
  }
  internal static Version Parse(string label){
    Version v;
    if(label!=null&&Version.TryParse(label.Trim().TrimStart('v','V'), out v)&&v.Build>=0)return new Version(v.Major,v.Minor,v.Build,Math.Max(0,v.Revision));
    return null;
  }
  static string LinkPath(string docs){
    string dir=Path.Combine(docs,@"Linc\out");
    if(!Real(dir,true))return null;
    try{
      return Directory.EnumerateDirectories(dir,"release-*",SearchOption.TopDirectoryOnly).Take(64).Where(x=>Real(x,true))
        .Select(x=>Path.Combine(x,"Link.exe")).Where(x=>Real(x,false))
        .Where(x=>{try{return FileVersionInfo.GetVersionInfo(x).ProductName=="Link";}catch{return false;}})
        .Select(x=>new {Path=x,Version=VersionOf(x)}).Where(x=>x.Version!=null)
        .OrderByDescending(x=>x.Version).Select(x=>x.Path).FirstOrDefault();
    }catch{return null;}
  }
  static string MixVersionPath(string path){
    if(String.IsNullOrEmpty(path))return null;
    return Path.Combine(Path.GetDirectoryName(path),"Mix.exe");
  }
  public static Version InstalledVersion(string name,string target){
    if(name=="Mix")return VersionOf(MixVersionPath(target));
    return name=="Blink"?BlinkVersion(target):VersionOf(target);
  }
  public static string Pretty(Version version){return version==null?null:version.ToString(version.Revision>0?4:3);}
  public static ToolEntry[] Read(string docs,string desktop,string local){
    var a=new[]{
      new ToolEntry("Slot","Виджеты, обои и рабочий стол","▦","#A2B6FF","Slot"),
      new ToolEntry("Sync","Экран телефона на компьютере","↔","#90DCCA","Sync"),
      new ToolEntry("Link","Удалённая помощь с подтверждением","⌁","#8DD8F9","Link"),
      new ToolEntry("View","Видео из браузера поверх окон","▷","#C1ADF7","View",true),
      new ToolEntry("Blink","Локальный инструмент Blink","◈","#FFD497","Blink"),
      new ToolEntry("Mix","Громкость по приложениям","♫","#80E0D0","Mix"),
      new ToolEntry("Space","Место на диске и безопасная очистка","○","#A6D9CD","Space"),
      new ToolEntry("Preset","Профили настроек Dota 2 и CS2","○","#C1ADF7","Preset")
    };
    a[0].Target=First(Path.Combine(local,@"Programs\Slot\Slot.exe"));
    a[1].Target=First(Path.Combine(docs,@"Sync\Sync.exe"));
    a[2].Target=LinkPath(docs);
    var parent=Path.GetDirectoryName(docs);
    var viewCandidates=parent==null?new[]{Path.Combine(docs,@"Float\extension")}:
      new[]{Path.Combine(parent,@"Downloads\View\extension"),Path.Combine(docs,@"View\extension"),Path.Combine(docs,@"Float\extension")};
    foreach(var view in viewCandidates){
      if(!Real(view,true))continue;
      var candidate=new ToolEntry("View","","","","View",true);
      if(UseSelected(candidate,Path.Combine(view,"manifest.json"))&&(a[3].Version==null||candidate.Version>a[3].Version)){
        a[3].Target=candidate.Target;a[3].Version=candidate.Version;
      }
    }
    a[4].Target=First(Path.Combine(desktop,@"проекты\Blink\Blink.exe"),Path.Combine(docs,@"Blink\Blink.exe"));
    var mix=Path.Combine(local,@"Programs\Mix");
    if(Real(mix,true)&&Real(Path.Combine(mix,"Mix.exe"),false))
      a[5].Target=First(Path.Combine(mix,"Mix.Launcher.exe"),Path.Combine(mix,"Mix.exe"));
    foreach(var item in a){
      if(item.Available&&!item.Extension)item.Version=InstalledVersion(item.Name,item.Target);
      // Don't offer to run the known flagged legacy release, even if it is still installed.
      if(item.Name=="Slot"&&item.Version==new Version(1,3,36,0)){item.Target=null;item.VersionLabel="Эта сборка отключена";continue;}
      item.VersionLabel=item.Available?(item.Extension?"Файлы расширения":"На этом ПК")+(item.Version==null?"":" · "+Pretty(item.Version)):"Не найдено на этом ПК";
    }
    return a;
  }

  public static bool UseSelected(ToolEntry item,string path){
    try{
      if(!Path.IsPathRooted(path)||!Real(path,false))return false;
      path=Path.GetFullPath(path);
      if(item.Extension){
        if(!String.Equals(Path.GetFileName(path),"manifest.json",StringComparison.OrdinalIgnoreCase))return false;
        var meta=Json(LimitText(path,16384));
        object name,value;
        if(meta==null||!meta.TryGetValue("name",out name)||!Object.Equals(name,"View")||
           !meta.TryGetValue("version",out value))return false;
        var version=Parse(value as string);var folder=Path.GetDirectoryName(path);
        if(version==null||!Real(folder,true))return false;
        item.Target=folder;item.Version=version;
      }else{
        bool mixLauncher=item.Name=="Mix"&&String.Equals(Path.GetFileName(path),"Mix.Launcher.exe",StringComparison.OrdinalIgnoreCase);
        if(!mixLauncher&&!String.Equals(Path.GetFileName(path),item.Name+".exe",StringComparison.OrdinalIgnoreCase))return false;
        if(mixLauncher&&!Real(MixVersionPath(path),false))return false;
        var folder=Path.GetDirectoryName(path);
        if(!Real(folder,true))return false;
        if(item.Name=="Mix"&&!mixLauncher){
          var updater=Path.Combine(folder,"Mix.Launcher.exe");
          if(Real(updater,false))path=updater;
        }
        var version=InstalledVersion(item.Name,path);
        if(item.Name=="Slot"&&version==new Version(1,3,36,0))return false;
        item.Target=path;item.Version=version;
      }
      item.Managed=false;
      item.VersionLabel=(item.Extension?"Файлы расширения":"На этом ПК")+(item.Version==null?"":" · "+Pretty(item.Version));
      return true;
    }catch{return false;}
  }
  public static void ReadSelections(IEnumerable<ToolEntry> tools,string root){
    foreach(var item in tools){
      var path=LimitText(Path.Combine(root,item.Name+".path"),4096);
      if(path!=null)UseSelected(item,path.Trim());
    }
  }
  internal static Version LatestFrom(string json){
    object value;var parsed=Json(json);
    return parsed!=null&&parsed.TryGetValue("tag_name",out value)?Parse(value as string):null;
  }
  internal static string NotesFrom(string json,Version expected){
    object tag,body,draft,prerelease;
    var doc=Json(json);
    if(expected==null||doc==null||!doc.TryGetValue("tag_name",out tag)||!String.Equals(tag as string,"v"+Pretty(expected),StringComparison.Ordinal)||
       !doc.TryGetValue("draft",out draft)||!Object.Equals(draft,false)||
       !doc.TryGetValue("prerelease",out prerelease)||!Object.Equals(prerelease,false)||
       !doc.TryGetValue("body",out body)||!(body is string))return null;
    string raw=((string)body).Replace("\r\n","\n").Replace('\r','\n');
    if(String.IsNullOrWhiteSpace(raw))return null;
    const int limit=4300;
    bool clipped=raw.Length>limit;
    if(clipped)raw=raw.Substring(0,Char.IsHighSurrogate(raw[limit-1])?limit-1:limit);
    var plain=new StringBuilder(raw.Length);
    foreach(char c in raw){
      if(c=='\n'||c=='\t'||(!Char.IsControl(c)&&Char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format))
        plain.Append(c=='\t'?' ':c);
    }
    var lines=plain.ToString().Split('\n').Take(65).Select(line=>{
      string clean=line.Trim();
      while(clean.StartsWith("#",StringComparison.Ordinal))clean=clean.Substring(1).TrimStart();
      if(clean.StartsWith("- ",StringComparison.Ordinal)||clean.StartsWith("* ",StringComparison.Ordinal))clean="• "+clean.Substring(2);
      return clean;
    }).ToArray();
    string text=String.Join("\n",lines).Trim();
    return text.Length==0?null:text+(clipped||plain.ToString().Count(c=>c=='\n')>=65?"\n…":"");
  }
  public static string ReleaseNotes(string repo,Version version,CancellationToken cancel){
    var tag=Pretty(version);
    if(tag==null)return null;
    return NotesFrom(FetchRelease(repo,"tags/v"+tag,cancel),version);
  }
  public static Version Latest(string repo,CancellationToken cancel){
    return LatestFrom(FetchRelease(repo,"latest",cancel));
  }
  static string FetchRelease(string repo,string suffix,CancellationToken cancel){
    if(repo!="Slot"&&repo!="Sync"&&repo!="Link"&&repo!="View"&&repo!="Blink"&&repo!="Mix"&&repo!="Space"&&repo!="Preset")return null;
    cancel.ThrowIfCancellationRequested();
    var req=(HttpWebRequest)WebRequest.Create("https://api.github.com/repos/uvi0n/"+repo+"/releases/"+suffix);
    req.AllowAutoRedirect=false;req.Timeout=6000;req.ReadWriteTimeout=6000;req.UserAgent="uvi0n-Hub";
    req.Accept="application/vnd.github+json";
    using(cancel.Register(()=>req.Abort()))
    using(var response=(HttpWebResponse)req.GetResponse()){
      if(response.StatusCode!=HttpStatusCode.OK||response.ContentLength>65536)return null;
      using(var source=response.GetResponseStream())using(var bytes=new MemoryStream()){
        var buf=new byte[4096];int n;
        while((n=source.Read(buf,0,buf.Length))>0){cancel.ThrowIfCancellationRequested();if(bytes.Length+n>65536)return null;bytes.Write(buf,0,n);}
        return Encoding.UTF8.GetString(bytes.ToArray());
      }
    }
  }
}
