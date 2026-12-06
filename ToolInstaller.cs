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
    new Package("Slot","v1.3.35","Slot.exe","768ac7c8be803419a1c1a91ba71af83620bc89cdaa4e168edf71302c2f23343b","Slot.exe",4*MiB,false),
    new Package("Sync","v0.1.5","Sync-Windows-x64.zip","9670178eab7f1745191ba11a66ec092a33163ac4e6a8631127b0ec4f6ad3ce9f","Sync.exe",1*MiB,true),
    new Package("Link","v0.1.5","Link-Windows-x64.zip","422e550ccc90b031549fa45df62251bd556d33fa5d2dc76d85fee174574245d2","Link.exe",1*MiB,true),
    new Package("View","v0.1.3","View-Chrome-Edge.zip","735e9bcf890a8daf7cb57938c21e5972a31282ef950d5a21eaaee33d8688f9c5",@"extension\manifest.json",1*MiB,true),
    new Package("Blink","v9.1.2","Blink-Windows-x64.zip","b0c946ef57a2d7d2a8688b6e5bac43b3a0b2721bb7d7facc6d0095ae035b1abb",@"Blink\Blink.exe",30*MiB,true)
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
    string current=InstalledAt(root,p,p.Tag);
    if(current!=null){tag=p.Tag;return current;}
    var previous=name=="Link"?new[]{"v0.1.4","v0.1.3"}:name=="Sync"?new[]{"v0.1.4"}:
                 name=="View"?new[]{"v0.1.2"}:name=="Blink"?new[]{"v9.1.1"}:new string[0];
    foreach(var known in previous){
      string older=InstalledAt(root,p,known);
      if(older!=null){tag=known;return older;}
    }
    return null;
  }
  static string InstalledAt(string root,Package p,string tag){
    string home=Path.Combine(root,"tools"), app=Path.Combine(home,p.Name), folder=Path.Combine(app,tag);
    string candidate=Path.Combine(folder,p.Entry);
    if(!RealDir(root)||!RealDir(home)||!RealDir(app)||!RealDir(folder)||!RealDir(Path.GetDirectoryName(candidate)))return null;
    try{return File.Exists(candidate)&&(File.GetAttributes(candidate)&FileAttributes.ReparsePoint)==0?candidate:null;}
    catch{return null;}
  }
  static bool RealDir(string p){try{return Directory.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)==0;}catch{return false;}}
  static void EnsureDir(string p){Directory.CreateDirectory(p);if(!RealDir(p))throw new IOException("Недопустимая папка установки.");}
  static bool Host(Uri u){
    return u.IsAbsoluteUri&&u.Scheme==Uri.UriSchemeHttps&&u.IsDefaultPort&&u.UserInfo.Length==0&&
      (u.Host.Equals("github.com",StringComparison.OrdinalIgnoreCase)||u.Host.EndsWith(".githubusercontent.com",StringComparison.OrdinalIgnoreCase));
  }
  static void Download(Package p,string file,CancellationToken cancel){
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
  public static string Install(string root,string name,CancellationToken cancel,IProgress<string> progress=null){
    cancel.ThrowIfCancellationRequested();
    var p=Find(name);if(p==null)throw new ArgumentException("Нет проверенного источника.");
    if(!RealDir(root))throw new IOException("Недопустимая папка Hub.");
    string home=Path.Combine(root,"tools"), app=Path.Combine(home,name), final=DirectoryFor(root,p);
    EnsureDir(home);EnsureDir(app);
    string already=InstalledAt(root,p,p.Tag);
    if(already!=null)return already;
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
      if(!File.Exists(Path.Combine(files,p.Entry)))throw new IOException("В пакете не найдено приложение.");
      cancel.ThrowIfCancellationRequested();
      Directory.Move(files,final);
      return Path.Combine(final,p.Entry);
    }finally{
      if(RealDir(stage))try{Directory.Delete(stage,true);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
  }
}
