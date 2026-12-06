using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Collections.Generic;

sealed class Package {
  public readonly string Name, Tag, Asset, Sha, Entry;
  public readonly int Limit;
  public readonly bool Zip;
  public Package(string name,string tag,string asset,string sha,string entry,int limit,bool zip) {
    Name=name;Tag=tag;Asset=asset;Sha=sha;Entry=entry;Limit=limit;Zip=zip;
  }
}
static class ToolInstaller {
  const int MiB=1024*1024;
  static readonly Package[] packages={
    new Package("Slot","v1.3.50","Slot.exe","499df5932977fc87c3bb39e20b03ec5e55e34d3f772a420926c3ff9f4af26938","Slot.exe",4*MiB,false),
    new Package("Sync","v0.1.9","Sync-Windows-x64.zip","3d75cfe42d208fb82f9854aa5bcbfcc8042e50de107703ff4177539e278824b8","Sync.exe",1*MiB,true),
    new Package("Link","v0.1.10","Link-Windows-x64.zip","78693f005adb514ab69b7ae9f4462a440ead7458eec875e9801fae093be660d7","Link.exe",1*MiB,true),
    new Package("View","v0.2.5","View-Chrome-Edge.zip","9ef4964d9f7190d459726bd51a23bf27db294290def04e3c9ee1db5075d39ad9",@"extension\manifest.json",1*MiB,true),
    new Package("Blink","v9.1.5","Blink-Windows-x64.zip","cf59b8b8686751e0c6098c4887332ca2afe10a3b30f47d20fc4da795a2f52808",@"Blink\Blink.exe",30*MiB,true),
    new Package("Mix","v0.1.16","Mix-win-x64.zip","b847f97b8f27af49c353a0822d73a97715d5e440cbd0dab2e349bc0b43d1b243","Mix.Launcher.exe",4*MiB,true),
    new Package("Space","v0.1.2","Space-Windows-x64.zip","5c7f78fcc60a3761b0fe399d70dfb625f19666ed1a6153a93d7200542fe46e03","Space.exe",2*MiB,true),
    new Package("Preset","v0.1.2","Preset-Windows-x64.zip","48b110fc0a7bd10a3d8817a8461022c630b95ee834690836fb3e3749db118b18","Preset.exe",1*MiB,true)
  };
  static Package Find(string name){return packages.FirstOrDefault(x=>x.Name==name);}
  public static string KnownVersion(string name){var p=Find(name);return p==null?null:p.Tag.TrimStart('v');}
  static string DirectoryFor(string root,Package p){return Path.Combine(root,"tools",p.Name,p.Tag);}
  public static string Installed(string root,string name){
    string tag;return Installed(root,name,out tag);
  }
  public static string Installed(string root,string name,out string tag){
    tag=null;
    var p=Find(name);if(p==null)return null;
    var candidates=Tags(p);
    var rollback=Path.Combine(root,"tools",name,"active-rollback");
    try{
      var info=new FileInfo(rollback);
      if(info.Exists&&info.Length<24&&(info.Attributes&FileAttributes.ReparsePoint)==0){
        string requested=File.ReadAllText(rollback);
        string previous=candidates.Contains(requested)?InstalledAt(root,p,requested):null;
        if(previous!=null){tag=requested;return previous;}
      }
    }catch(IOException){}catch(UnauthorizedAccessException){}
    foreach(var version in candidates){
      string installed=InstalledAt(root,p,version);
      if(installed!=null){tag=version;return installed;}
    }
    return null;
  }
  static string InstalledAt(string root,Package p,string tag){
    string home=Path.Combine(root,"tools"), app=Path.Combine(home,p.Name), folder=Path.Combine(app,tag);
    string candidate=Path.Combine(folder,p.Entry);
    if(!RealDir(root)||!RealDir(home)||!RealDir(app)||!RealDir(folder)||!RealDir(Path.GetDirectoryName(candidate)))return null;
    try{return ValidPackageEntry(p,folder,candidate)?candidate:null;}
    catch{return null;}
  }
  static bool ValidPackageEntry(Package p,string root,string candidate){
    if(!RealFile(candidate))return false;
    return p.Name!="Mix"||new[]{"Mix.exe","NAudio.Core.dll","NAudio.Wasapi.dll"}.All(x=>RealFile(Path.Combine(root,x)));
  }
  static bool RealFile(string p){try{return File.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)==0;}catch{return false;}}
  static bool RealDir(string p){try{return Directory.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)==0;}catch{return false;}}
  static void EnsureDir(string p){Directory.CreateDirectory(p);if(!RealDir(p))throw new IOException("Недопустимая папка установки.");}
  static bool Host(Uri u){
    return u.IsAbsoluteUri&&u.Scheme==Uri.UriSchemeHttps&&u.IsDefaultPort&&u.UserInfo.Length==0&&
      (u.Host.Equals("github.com",StringComparison.OrdinalIgnoreCase)||u.Host.EndsWith(".githubusercontent.com",StringComparison.OrdinalIgnoreCase));
  }
  static void Download(Package p,string file,CancellationToken cancel){
    for(int attempt=0;;attempt++){
      try{DownloadOnce(p,file,cancel);return;}
      catch(WebException error){
        cancel.ThrowIfCancellationRequested();
        var response=error.Response as HttpWebResponse;
        int code=response==null?0:(int)response.StatusCode;
        if(response!=null)response.Dispose();
        bool transient=error.Status==WebExceptionStatus.Timeout||error.Status==WebExceptionStatus.ConnectFailure||
          error.Status==WebExceptionStatus.NameResolutionFailure||error.Status==WebExceptionStatus.ReceiveFailure||
          error.Status==WebExceptionStatus.SendFailure||code==502||code==503||code==504;
        if(attempt>0||!transient)throw;
        if(File.Exists(file))File.Delete(file);
        if(cancel.WaitHandle.WaitOne(600))cancel.ThrowIfCancellationRequested();
      }
    }
  }
  static void DownloadOnce(Package p,string file,CancellationToken cancel){
    var url=new Uri("https://github.com/uvi0n/"+p.Name+"/releases/download/"+p.Tag+"/"+p.Asset);
    for(int hop=0;hop<5;hop++){
      if(!Host(url))throw new IOException("GitHub перенаправил на неизвестный адрес.");
      cancel.ThrowIfCancellationRequested();
      var request=(HttpWebRequest)WebRequest.Create(url);
      request.UserAgent="uvi0n-Hub";request.AllowAutoRedirect=false;request.Timeout=15000;request.ReadWriteTimeout=15000;
      using(cancel.Register(()=>request.Abort()))
      using(var response=(HttpWebResponse)request.GetResponse()){
        int code=(int)response.StatusCode;
        if(code>=300&&code<400){url=new Uri(url,response.Headers[HttpResponseHeader.Location]);continue;}
        if(code!=200||response.ContentLength>p.Limit)throw new IOException("Не удалось получить пакет.");
        using(var input=response.GetResponseStream())using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
          CopyLimited(input,stream,p.Limit,cancel);
          if(response.ContentLength>=0&&response.ContentLength!=stream.Length)throw new IOException("Загрузка оборвалась.");
        }
        return;
      }
    }
    throw new IOException("Слишком много перенаправлений.");
  }
  static void CopyLimited(Stream from,Stream to,long cap,CancellationToken token){
    byte[] b=new byte[32768];int n;long written=0;
    while((n=from.Read(b,0,b.Length))>0){
      token.ThrowIfCancellationRequested();
      written+=n;if(written>cap)throw new IOException("Пакет превышает лимит.");
      to.Write(b,0,n);
    }
  }
  internal static string EntryPath(string root,string file){
    string clean=file.Replace('\\','/');
    if(clean.StartsWith("/",StringComparison.Ordinal))throw new IOException("Абсолютный путь в архиве.");
    var parts=clean.TrimEnd('/').Split('/');
    if(parts.Length>10||parts.Any(x=>x.Length==0||x=="."||x==".."||x.EndsWith(".")||x.EndsWith(" ")||
      x.Any(c=>c<32||"<>:\"|?*".Contains(c))))throw new IOException("Недопустимое имя файла в архиве.");
    if(parts.Any(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|\z)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
      throw new IOException("Зарезервированное имя Windows.");
    string full=Path.GetFullPath(Path.Combine(root,String.Join(@"\",parts)));
    if(!full.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Путь выходит из папки.");
    return full;
  }
  static void Extract(string archive,string root,CancellationToken cancel){
    var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    long total=0;
    using(var file=File.OpenRead(archive))using(var zip=new ZipArchive(file,ZipArchiveMode.Read,false)){
      if(zip.Entries.Count>96)throw new IOException("Слишком много файлов.");
      foreach(var entry in zip.Entries){
        cancel.ThrowIfCancellationRequested();
        string dst=EntryPath(root,entry.FullName);
        if(!names.Add(dst))throw new IOException("Повторяющийся файл.");
        if(entry.FullName.EndsWith("/",StringComparison.Ordinal)){EnsureDir(dst);continue;}
        total+=entry.Length;
        if(entry.Length>62L*MiB||total>90L*MiB)throw new IOException("Слишком большой архив.");
        EnsureDir(Path.GetDirectoryName(dst));
        using(var from=entry.Open())using(var to=new FileStream(dst,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
          CopyLimited(from,to,entry.Length,cancel);
          if(to.Length!=entry.Length)throw new IOException("Архив повреждён.");
        }
      }
    }
  }
  static string[] Prior(string name){
    return name=="Link"?new[]{"v0.1.9","v0.1.8","v0.1.7","v0.1.6","v0.1.5","v0.1.4","v0.1.3"}:name=="Sync"?new[]{"v0.1.8","v0.1.7","v0.1.6","v0.1.5","v0.1.4"}:
           name=="View"?new[]{"v0.2.4","v0.1.6","v0.1.3","v0.1.2"}:name=="Blink"?new[]{"v9.1.4","v9.1.3","v9.1.2","v9.1.1"}:
           name=="Slot"?new[]{"v1.3.49","v1.3.48","v1.3.45","v1.3.35"}:name=="Mix"?new[]{"v0.1.7","v0.1.6"}:name=="Space"?new[]{"v0.1.1","v0.1.0"}:name=="Preset"?new[]{"v0.1.1","v0.1.0"}:new string[0];
  }
  static string[] Tags(Package p){return new[]{p.Tag}.Concat(Prior(p.Name)).Distinct(StringComparer.Ordinal).ToArray();}
  public static bool OwnsEntryPath(string root,string name,string path){
    var p=Find(name);if(p==null)return false;
    return Tags(p).Any(tag=>String.Equals(
      Path.GetFullPath(Path.Combine(root,"tools",name,tag,p.Entry)),
      Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase));
  }
  public static string PreviousTag(string root,string name){
    var p=Find(name);if(p==null)return null;
    string active;
    if(Installed(root,name,out active)==null)return null;
    return Tags(p).SkipWhile(tag=>tag!=active).Skip(1).FirstOrDefault(tag=>InstalledAt(root,p,tag)!=null);
  }
  public static bool HasPrevious(string root,string name){return PreviousTag(root,name)!=null;}
  public static void Rollback(string root,string name){
    var previous=PreviousTag(root,name);
    if(previous==null)throw new IOException("Нет более ранней версии.");
    var app=Path.Combine(root,"tools",name);
    string file=Path.Combine(app,"active-rollback");
    if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("Недопустимый файл активации.");
    var temp=Path.Combine(app,"active-"+Guid.NewGuid().ToString("N"));
    File.WriteAllText(temp,previous);
    try{if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);}
    finally{if(File.Exists(temp))File.Delete(temp);}
  }
  static void ClearRollback(string root,Package p){
    string file=Path.Combine(root,"tools",p.Name,"active-rollback");
    if(File.Exists(file))File.Delete(file);
  }
  public static string Remove(string root,string name){
    var p=Find(name);
    if(p==null)throw new IOException("Неизвестное приложение.");
    var home=Path.Combine(Path.GetFullPath(root),"tools");var app=Path.Combine(home,name);
    if(!RealDir(root)||!RealDir(home)||!RealDir(app))throw new IOException("Не найдена установка Hub.");
    var installed=Tags(p).Where(x=>InstalledAt(root,p,x)!=null).ToArray();
    if(installed.Length==0)throw new IOException("Не найдена установка Hub.");
    var archive=Path.Combine(root,"removed-tools");EnsureDir(archive);
    var target=Path.Combine(archive,name+"-"+Guid.NewGuid().ToString("N"));EnsureDir(target);
    var paths=installed.Select(tag=>new{
      Source=Path.GetFullPath(Path.Combine(app,tag)),
      Destination=Path.GetFullPath(Path.Combine(target,tag))
    }).ToArray();
    if(paths.Any(x=>!x.Source.StartsWith(app+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                    !x.Destination.StartsWith(target+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                    !RealDir(x.Source)))throw new IOException("Недопустимая папка удаления.");
    int moved=0;
    try{
      foreach(var pair in paths){Directory.Move(pair.Source,pair.Destination);moved++;}
    }catch{
      for(int k=moved-1;k>=0;k--)try{Directory.Move(paths[k].Destination,paths[k].Source);}catch(IOException){}catch(UnauthorizedAccessException){}
      throw;
    }
    ClearRollback(root,p);
    return target;
  }
  public static string Install(string root,string name,CancellationToken cancel,IProgress<string> progress=null){
    cancel.ThrowIfCancellationRequested();
    var p=Find(name);if(p==null)throw new ArgumentException("Нет проверенного источника.");
    if(!RealDir(root))throw new IOException("Недопустимая папка Hub.");
    string home=Path.Combine(root,"tools"), app=Path.Combine(home,name), final=DirectoryFor(root,p);
    EnsureDir(home);EnsureDir(app);
    string already=InstalledAt(root,p,p.Tag);
    if(already!=null){ClearRollback(root,p);return already;}
    if(Directory.Exists(final))throw new IOException("Папка версии уже есть. Hub не перезаписывает её.");
    var stage=Path.Combine(app,".incoming-"+Guid.NewGuid().ToString("N"));
    var files=Path.Combine(stage,"payload");EnsureDir(stage);EnsureDir(files);
    try{
      var package=Path.Combine(stage,"download");
      if(progress!=null)progress.Report("Скачиваю…");
      Download(p,package,cancel);
      if(progress!=null)progress.Report("Проверяю пакет…");
      cancel.ThrowIfCancellationRequested();
      using(var input=File.OpenRead(package))using(var sha=SHA256.Create()){
        string hash=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        if(hash!=p.Sha)throw new IOException("Контрольная сумма пакета не совпала. Ничего не установлено.");
      }
      if(progress!=null)progress.Report("Сохраняю файлы…");
      cancel.ThrowIfCancellationRequested();
      if(p.Zip)Extract(package,files,cancel);
      else File.Move(package,Path.Combine(files,p.Entry));
      if(!ValidPackageEntry(p,files,Path.Combine(files,p.Entry)))throw new IOException("В пакете не найдено приложение.");
      cancel.ThrowIfCancellationRequested();
      Directory.Move(files,final);ClearRollback(root,p);
      return Path.Combine(final,p.Entry);
    }finally{
      if(RealDir(stage))try{Directory.Delete(stage,true);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
  }
}
