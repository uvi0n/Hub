
using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Threading;
using System.Reflection;

static class HubUpdate {
  public const string Releases="https://github.com/uvi0n/Hub/releases";
  const string LatestApi="https://api.github.com/repos/uvi0n/Hub/releases/latest";
  public static readonly bool Online=true;
  const string ManifestFile="hub-update.txt", SignatureFile="hub-update.sig";
  const string BinaryFile="Hub-update.exe", PendingName=".hub-update", DisableName=".hub-no-auto-update";
  const int MaxExe=4*1024*1024;
  internal const string Modulus="oc8kMXTwMkr4NKIFxRsfuKVjwt6qhB279jgI5IBosCs0DBuSK5njhbnz2LyI8r5nkEIvOYOUgHlx64bhQSC9aZCE5Vg6FdJ11zScDisXdIDqFGEFI88SqmtS3R1nBvQBdHU7et+W6gxAUXdp3WPRoT6AW+KgKK777TEGD2stFLbPwGyGeRVQU+byJQ/YRrWXSc2EK0V+i7TzICuOG6cOn7fuwcC+gDknmg0WeqElr7Ge4PYKDTpnnYQFSV5EA4SyelhQcnMH4PrUN8V2aYxDfgmYeZFitYmFQy4rCgwk3PeAIHmlWkhTXnLCzhNgGf11sR7aeU8M5DtsS9liMPUQORrN48B0dhxvmZKaBYDhljQf/lTSboaqvvij4/3TiZ0tI9cbnrDWwcPK9yuryZ9M2JEX2c7NI2di4mVHplJjpNt0EvTf4KiS9MJXIA5nh14wWxLvvBdkDQ5mitUJkGBucb/GkMmOO6dJZq7bcQKxxK5KoAw6nm9E8QAcgDEJeCtZ";
  public static Version Current { get {return Assembly.GetExecutingAssembly().GetName().Version;} }
  public static bool Enabled(string root){return !File.Exists(Path.Combine(root,DisableName));}
  public static void SetEnabled(string root,bool enabled){
    var file=Path.Combine(root,DisableName);
    if(enabled)File.Delete(file);
    else File.WriteAllText(file,"Automatic update checks are off.\n",new UTF8Encoding(false));
  }
  static string Hex(byte[] value){return BitConverter.ToString(value).Replace("-","").ToLowerInvariant();}
  static Version Authenticate(byte[] manifest,byte[] sig,out string hash) {
    hash=null;
    if(manifest.Length>512||sig.Length!=384)return null;
    using(var rsa=new RSACng()){
      rsa.ImportParameters(new RSAParameters{Modulus=Convert.FromBase64String(Modulus),Exponent=new byte[]{1,0,1}});
      if(!rsa.VerifyData(manifest,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))return null;
    }
    var m=Regex.Match(Encoding.ASCII.GetString(manifest),@"\Ahub-update-v1\n([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})\n([0-9a-f]{64})\n\z");
    Version v;
    if(!m.Success||!Version.TryParse(m.Groups[1].Value,out v)||v.ToString()!=m.Groups[1].Value)return null;
    hash=m.Groups[2].Value;
    return v;
  }
  static bool RealFile(string p){return File.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)==0;}
  static bool RealDir(string p){return Directory.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)==0;}
  static byte[] ReadSmall(string file,int limit){
    if(!RealFile(file))throw new IOException("Missing update file.");
    using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
      if(f.Length>limit)throw new IOException("Update file exceeds size limit.");
      var bytes=new byte[(int)f.Length];
      int off=0,n;
      while(off<bytes.Length&&(n=f.Read(bytes,off,bytes.Length-off))>0)off+=n;
      if(off!=bytes.Length)throw new IOException("Incomplete update file.");
      return bytes;
    }
  }
  static bool Matches(Stream f,string expected){
    if(f.Length<16384||f.Length>MaxExe)return false;
    using(var sha=SHA256.Create()){f.Position=0;return Hex(sha.ComputeHash(f))==expected;}
  }
  static Version BinaryVersion(string path){
    var f=FileVersionInfo.GetVersionInfo(path);
    if(f.ProductName!="Hub")throw new IOException("Not a Hub executable.");
    return new Version(f.FileMajorPart,f.FileMinorPart,f.FileBuildPart,f.FilePrivatePart);
  }
  static Version Validate(string dir,out string digest){
    digest=null;
    if(!RealDir(dir))return null;
    try{
      var v=Authenticate(ReadSmall(Path.Combine(dir,ManifestFile),512),ReadSmall(Path.Combine(dir,SignatureFile),384),out digest);
      string exe=Path.Combine(dir,BinaryFile);
      if(v==null||!RealFile(exe))return null;
      using(var f=File.OpenRead(exe)){if(!Matches(f,digest)||BinaryVersion(exe)!=v)return null;}
      return v;
    }catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}catch(CryptographicException){return null;}
  }
  internal static string ExactRelease(Version v){
    if(v==null||v.Major>99999||v.Minor>99999||v.Build<0||v.Build>99999||v.Revision>0)return null;
    return Releases+"/download/v"+v.ToString(3)+"/";
  }
  static byte[] Fetch(Uri uri,int max,CancellationToken cancel,bool optional,bool metadata=false){
    ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
    for(int hop=0;hop<5;hop++){
      bool trusted=metadata ? hop==0&&uri.Host=="api.github.com"&&uri.AbsolutePath=="/repos/uvi0n/Hub/releases/latest" :
        uri.Host=="github.com"||uri.Host.EndsWith(".githubusercontent.com",StringComparison.OrdinalIgnoreCase);
      if(uri.Scheme!=Uri.UriSchemeHttps||!uri.IsDefaultPort||uri.UserInfo.Length!=0||!trusted)throw new IOException("Unexpected update host.");
      cancel.ThrowIfCancellationRequested();
      var request=(HttpWebRequest)WebRequest.Create(uri);
      request.UserAgent="Hub/"+Current;request.AllowAutoRedirect=false;
      if(metadata)request.Accept="application/vnd.github+json";
      request.Headers[HttpRequestHeader.CacheControl]="no-cache";
      request.Timeout=9000;request.ReadWriteTimeout=9000;
      request.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.Reload);
      using(cancel.Register(()=>request.Abort())){
        HttpWebResponse response;
        try{response=(HttpWebResponse)request.GetResponse();}
        catch(WebException ex){using(var error=ex.Response as HttpWebResponse){if(optional&&error!=null&&error.StatusCode==HttpStatusCode.NotFound)return null;}throw;}
        using(response){
          int status=(int)response.StatusCode;
          if(status>=300&&status<400){uri=new Uri(uri,response.Headers[HttpResponseHeader.Location]);continue;}
          if(status!=200||response.ContentLength>max)throw new IOException("Unexpected update response.");
          using(var incoming=response.GetResponseStream())using(var bytes=new MemoryStream()){
            var buf=new byte[16384];int n;
            while((n=incoming.Read(buf,0,buf.Length))>0){
              cancel.ThrowIfCancellationRequested();if(bytes.Length+n>max)throw new IOException("Update download too large.");bytes.Write(buf,0,n);
            }
            if(response.ContentLength>=0&&bytes.Length!=response.ContentLength)throw new IOException("Incomplete update.");
            return bytes.ToArray();
          }
        }
      }
    }
    throw new IOException("Too many redirects.");
  }
  static void RemoveStage(string dir){
    if(!RealDir(dir))return;
    try{
      foreach(var n in new[]{ManifestFile,SignatureFile,BinaryFile}){var p=Path.Combine(dir,n);if(RealFile(p))File.Delete(p);}
      Directory.Delete(dir,false);
    }catch(IOException){}catch(UnauthorizedAccessException){}
  }
  public static string Check(string root, CancellationToken token,bool manual){
    if(!RealDir(root)||!RealFile(Path.Combine(root,"Hub.exe")))throw new IOException("Распакуй Hub в обычную папку, где можно сохранять файлы.");
    if(!manual&&!Enabled(root))return "Автообновление выключено.";
    string pending=Path.Combine(root,PendingName), existingHash;
    var ready=Validate(pending,out existingHash);
    if(ready!=null&&ready>Current)return "Hub "+ready.ToString(3)+" загружен. Установится при следующем запуске.";
    if(Directory.Exists(pending))RemoveStage(pending);
    token.ThrowIfCancellationRequested();
    var directory=Path.Combine(root,"releases");
    bool local=RealDir(directory)&&RealFile(Path.Combine(directory,ManifestFile));
    string exact=null;
    Version announced=null;
    if(!local){
      if(!Online)return "Подписанных обновлений пока нет.";
      var freshness=DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
      var metadata=Fetch(new Uri(LatestApi+"?fresh="+freshness),65536,token,true,true);
      if(metadata==null)return "Подписанных обновлений пока нет.";
      announced=Catalog.LatestFrom(Encoding.UTF8.GetString(metadata));
      exact=ExactRelease(announced);
      if(exact==null)throw new IOException("Не удалось определить точную версию релиза.");
      if(announced<=Current)return "Установлена последняя версия Hub.";
    }
    Func<string,int,bool,byte[]> file=(name,limit,optional)=>local?ReadSmall(Path.Combine(directory,name),limit):
      Fetch(new Uri(exact+name),limit,token,optional);
    var manifest=file(ManifestFile,512,true);
    if(manifest==null)return "Подписанных обновлений пока нет.";
    var sig=file(SignatureFile,384,false);
    string hash;
    var v=Authenticate(manifest,sig,out hash);
    if(v==null||(announced!=null&&v!=announced))throw new IOException("Подпись или версия обновления не прошла проверку.");
    if(v<=Current)return "Установлена последняя версия Hub.";
    var exe=file(BinaryFile,MaxExe,false);
    using(var input=new MemoryStream(exe)){if(!Matches(input,hash))throw new IOException("Контрольная сумма обновления не совпала.");}
    string tmp=Path.Combine(root,".hub-stage-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tmp);
    try{
      File.WriteAllBytes(Path.Combine(tmp,ManifestFile),manifest);
      File.WriteAllBytes(Path.Combine(tmp,SignatureFile),sig);
      File.WriteAllBytes(Path.Combine(tmp,BinaryFile),exe);
      string verify;
      if(Validate(tmp,out verify)!=v)throw new IOException("Не удалось проверить сохранённую сборку.");
      token.ThrowIfCancellationRequested();
      Directory.Move(tmp,pending);
    }finally{RemoveStage(tmp);}
    return "Hub "+v.ToString(3)+" загружен. Установится при следующем запуске.";
  }
  public static bool StartPending(string root,bool test,bool allowDisabled){
    try{
      string digest;
      var dir=Path.Combine(root,PendingName);
      var v=Validate(dir,out digest);
      var exe=Path.Combine(dir,BinaryFile);
      if(!RealDir(root)||!RealFile(Path.Combine(root,"Hub.exe"))||(!allowDisabled&&!Enabled(root))||v==null||v<=Current)return false;
      using(var locked=new FileStream(exe,FileMode.Open,FileAccess.Read,FileShare.Read)){
        if(!Matches(locked,digest))return false;
        Process.Start(new ProcessStartInfo(exe,"--apply-hub-update "+Process.GetCurrentProcess().Id+(test?" --test":"")){
          WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden});
      }
      return true;
    }catch(Exception){return false;}
  }
  public static int Apply(string executingExe,int parentId,bool test){
    string pending=Path.GetDirectoryName(Path.GetFullPath(executingExe));
    if(Path.GetFileName(pending)!=PendingName||Path.GetFileName(executingExe)!=BinaryFile||!RealDir(pending))return 5;
    string root=Path.GetDirectoryName(pending), target=Path.Combine(root,"Hub.exe");
    if(!RealFile(target))return 6;
    string digest;
    var version=Validate(pending,out digest);
    if(version==null||version!=Current)return 7;
    try{
      using(var p=Process.GetProcessById(parentId)){
        if(!String.Equals(p.MainModule.FileName,target,StringComparison.OrdinalIgnoreCase))return 8;
        if(!p.WaitForExit(12000))return 9;
      }
    }catch(ArgumentException){} catch(InvalidOperationException){}
    string incoming=Path.Combine(root,".hub-incoming-"+Guid.NewGuid().ToString("N")+".exe");
    string previous=Path.Combine(root,"Hub.previous.exe");
    bool replaced=false;
    try{
      if(version<=BinaryVersion(target))return 10;
      if(File.Exists(previous)&&!RealFile(previous))throw new IOException("Invalid backup path.");
      File.Copy(executingExe,incoming);
      using(var candidate=File.OpenRead(incoming)){if(!Matches(candidate,digest))throw new IOException("Saved update did not verify.");}
      for(int i=0;;i++){
        try{File.Replace(incoming,target,previous);replaced=true;break;}
        catch(IOException){if(i>=9)throw;Thread.Sleep(250);}
      }
      if(BinaryVersion(target)!=version)throw new IOException("Installed version did not verify.");
      if(test)File.WriteAllText(Path.Combine(root,"update-apply.ok"),version.ToString());
      else Process.Start(new ProcessStartInfo(target,"--skip-staged-update"){UseShellExecute=false,WorkingDirectory=root});
      return 0;
    }catch(Exception){
      if(replaced&&RealFile(previous)){try{File.Replace(previous,target,null);}catch{}}
      if(!test&&RealFile(target)){try{Process.Start(new ProcessStartInfo(target,"--skip-staged-update"){UseShellExecute=false,WorkingDirectory=root});}catch{}}
      return 11;
    }finally{if(RealFile(incoming))try{File.Delete(incoming);}catch{}}
  }
}
