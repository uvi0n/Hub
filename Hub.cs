using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Markup;

[assembly: AssemblyTitle("Hub")]
[assembly: AssemblyProduct("Hub")]
[assembly: AssemblyVersion("0.1.7.0")]
[assembly: AssemblyFileVersion("0.1.7.0")]

sealed class InlineProgress : IProgress<string> {
  readonly Action<string> action;
  public InlineProgress(Action<string> action){this.action=action;}
  public void Report(string value){action(value);}
}
static class HubApp {
  [STAThread] static int Main(string[] args) {
    ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
    string exe=Assembly.GetExecutingAssembly().Location, root=Path.GetDirectoryName(exe);
    if((args.Length==2||args.Length==3)&&args[0]=="--apply-hub-update"){
      int parent;
      return Int32.TryParse(args[1],out parent)&&parent>0?HubUpdate.Apply(exe,parent,args.Length==3&&args[2]=="--test"):4;
    }
    if(args.Length==2&&args[0]=="--update-check-test"){
      try{File.WriteAllText(args[1],HubUpdate.Check(root,CancellationToken.None,true));return 0;}
      catch(Exception e){File.WriteAllText(args[1],e.ToString());return 2;}
    }
    if(args.Length==1&&args[0]=="--update-apply-test")return HubUpdate.StartPending(root,true,false)?0:6;

    if(args.Length==2&&args[0]=="--install-tools-test"){
      string dir=args[1];
      try{
        Directory.CreateDirectory(dir);
        foreach(var name in new[]{"Slot","Sync","Link","View","Blink"}){
          string installed=ToolInstaller.Install(dir,name,CancellationToken.None);
          if(installed!=ToolInstaller.Installed(dir,name))throw new IOException(name+" not installed");
          if(installed!=ToolInstaller.Install(dir,name,CancellationToken.None))throw new IOException(name+" installed twice");
        }
        foreach(var name in new[]{"../bad.exe","a/../../bad.exe","/bad.exe","ok/CON.txt","ok/bad.txt:stream"}){
          bool rejected=false;try{ToolInstaller.EntryPath(dir,name);}catch(IOException){rejected=true;}
          if(!rejected)throw new IOException("Unsafe zip entry accepted.");
        }
        File.WriteAllText(Path.Combine(dir,"installer-test.txt"),"PASS: five official downloads, pinned hashes, safe extraction, retry, and traversal guards.");
        return 0;
      }catch(Exception e){File.WriteAllText(Path.Combine(dir,"installer-test.txt"),e.ToString());return 2;}
    }

    if(args.Length==2&&args[0]=="--installer-cancel-test"){
      string dir=args[1];Directory.CreateDirectory(dir);
      try{
        using(var token=new CancellationTokenSource()){
          token.Cancel();
          try{ToolInstaller.Install(dir,"View",token.Token);throw new IOException("Cancellation was ignored");}catch(OperationCanceledException){}
          if(Directory.Exists(Path.Combine(dir,"tools")))throw new IOException("Pre-cancel wrote to disk");
        }
        foreach(var phase in new[]{"Проверяю пакет…","Сохраняю файлы…"}){
          using(var token=new CancellationTokenSource()){
            try{
              ToolInstaller.Install(dir,"View",token.Token,new InlineProgress(s=>{if(s==phase)token.Cancel();}));
              throw new IOException("Cancellation was ignored at "+phase);
            }catch(OperationCanceledException){}
            var container=Path.Combine(dir,"tools","View");
            if(Directory.Exists(container)&&Directory.EnumerateFileSystemEntries(container).Any())throw new IOException("Cancelled View left files");
            if(ToolInstaller.Installed(dir,"View")!=null)throw new IOException("Cancelled file marked installed");
          }
        }
        if(ToolInstaller.Install(dir,"Link",CancellationToken.None)!=ToolInstaller.Installed(dir,"Link"))throw new IOException("Another tool did not install after cancellation");
        File.WriteAllText(Path.Combine(dir,"cancel-test.txt"),"PASS: cancelled before download, after download, before extraction, and installed a different tool after cancellation.");
        return 0;
      }catch(Exception e){File.WriteAllText(Path.Combine(dir,"cancel-test.txt"),e.ToString());return 2;}
    }

    if(args.Length==2&&args[0]=="--self-test"){
      try{var panel=new MainPanel(root,true);panel.Verify(args[1]);panel.Close();return 0;}
      catch(Exception e){File.WriteAllText(Path.Combine(args[1],"failure.txt"),e.ToString());return 2;}
    }
    bool first;
    using(var mutex=new Mutex(true,@"Local\uvi0n.Hub.App.v1",out first)){
      if(!first)return 0;
      if(args.Length==0&&HubUpdate.StartPending(root,false,false))return 0;
      return new Application{ShutdownMode=ShutdownMode.OnMainWindowClose}.Run(new MainPanel(root,false));
    }
  }
}

enum CatalogFilter { All, Local, Download, Updates }

sealed class MainPanel : Window {
  static Brush B(string hex) {return (Brush)new BrushConverter().ConvertFromString(hex);}
  readonly string root, docs, desk, local;
  readonly StackPanel body=new StackPanel{Margin=new Thickness(25,16,25,22)};
  readonly StackPanel list=new StackPanel();
  readonly TextBlock notice=new TextBlock();
  readonly TextBox search=new TextBox();
  readonly ComboBox filter=new ComboBox();
  readonly TextBlock catalogCount=new TextBlock();
  readonly Button check,refresh;
  readonly CheckBox automatic=new CheckBox();
  readonly DispatcherTimer timer;
  CancellationTokenSource running,installing;
  string downloading, downloadStatus;
  TextBlock downloadText;
  bool closing;
  ToolEntry[] tools;
  readonly Dictionary<string,Version> checkedVersions=new Dictionary<string,Version>(StringComparer.Ordinal);
  readonly string[] keys={"HubWindow","HubCard","HubInputBg","HubButtonBg","HubBorder","HubText","HubDim","HubAccent","HubOnAccent","HubStop","HubSelected","HubHover"};
  readonly string[] colors={"#0E1320","#171F30","#101725","#24314B","#2B3853","#EEF4FF","#A6B6D4","#ADC3FF","#111D39","#FFC0C8","#32446B","#18FFFFFF"};

  public MainPanel(string root,bool test) {
    this.root=root;
    docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    desk=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    Title="Hub · Мои приложения"; Width=850; Height=735; MinWidth=460; MinHeight=330;
    WindowStartupLocation=WindowStartupLocation.CenterScreen; UseLayoutRounding=true;
    FontFamily=new FontFamily("Segoe UI"); FontSize=14;
    using(var res=Assembly.GetExecutingAssembly().GetManifestResourceStream("Hub.Themes.xaml"))
      Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(res));
    for(int i=0;i<keys.Length;i++)Resources[keys[i]]=B(colors[i]);
    SetResourceReference(BackgroundProperty,"HubWindow");
    body.SetResourceReference(Panel.BackgroundProperty,"HubWindow");
    Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};

    var mast=new DockPanel{Margin=new Thickness(1,0,0,7)};
    using(var logo=Assembly.GetExecutingAssembly().GetManifestResourceStream("Hub.Brand.png")){
      Icon=BitmapFrame.Create(logo,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
    }
    var brand=new Image{Source=Icon,Width=25,Height=25,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
    DockPanel.SetDock(brand,Dock.Left);mast.Children.Add(brand);
    var version=Text("v"+HubUpdate.Current.ToString(3),12,"HubDim",false);
    DockPanel.SetDock(version,Dock.Right);mast.Children.Add(version);mast.Children.Add(Text("HUB",13,"HubAccent",true));body.Children.Add(mast);
    body.Children.Add(Text("Мои приложения",33,"HubText",true));
    body.Children.Add(Text("Запускай инструменты и проверяй новые версии из одного окна.",14,"HubDim",false));
    var controls=new DockPanel{Margin=new Thickness(0,12,0,8),LastChildFill=true};
    refresh=Btn("Обновить список",()=>{LoadCatalog();Render();});
    refresh.Margin=new Thickness(8,0,0,0);DockPanel.SetDock(refresh,Dock.Right);controls.Children.Add(refresh);
    search.Style=(Style)FindResource("HubInput");search.MaxLength=80;search.ToolTip="Поиск по названию или назначению · Ctrl+F";
    search.MinHeight=36;search.Padding=new Thickness(9,7,9,7);
    System.Windows.Automation.AutomationProperties.SetName(search,"Поиск приложений");
    var searchGroup=new Grid();
    searchGroup.Children.Add(search);
    var prompt=Text("Например: айфон, ютуб, виджеты",13,"HubDim",false);
    prompt.Margin=new Thickness(10,0,9,0);prompt.VerticalAlignment=VerticalAlignment.Center;prompt.IsHitTestVisible=false;
    searchGroup.Children.Add(prompt);
    var clear=Btn("×",()=>{search.Clear();search.Focus();});
    clear.HorizontalAlignment=HorizontalAlignment.Right;clear.VerticalAlignment=VerticalAlignment.Center;
    clear.Padding=new Thickness(9,0,9,0);clear.MinHeight=25;clear.Margin=new Thickness(0,0,6,0);
    clear.ToolTip="Очистить поиск · Esc";clear.Visibility=Visibility.Collapsed;
    System.Windows.Automation.AutomationProperties.SetName(clear,"Очистить поиск");
    search.Padding=new Thickness(9,7,40,7);
    searchGroup.Children.Add(clear);
    search.TextChanged+=(a,b)=>clear.Visibility=search.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
    search.TextChanged+=(a,b)=>prompt.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    controls.Children.Add(searchGroup);body.Children.Add(controls);
    var scope=new DockPanel{Margin=new Thickness(0,0,0,8),LastChildFill=true};
    filter.Style=(Style)FindResource("HubSelect");filter.Width=188;filter.MinHeight=33;filter.MaxDropDownHeight=210;
    filter.ItemsSource=new[]{"Все приложения","На этом ПК","Можно скачать","С обновлением"};
    filter.SelectedIndex=(int)CatalogFilter.All;
    System.Windows.Automation.AutomationProperties.SetName(filter,"Фильтр приложений");
    System.Windows.Automation.AutomationProperties.SetAutomationId(filter,"HubCatalogFilter");
    StyleText(catalogCount,12,"HubDim",false);catalogCount.Margin=new Thickness(12,0,0,0);
    catalogCount.VerticalAlignment=VerticalAlignment.Center;
    DockPanel.SetDock(filter,Dock.Left);scope.Children.Add(filter);scope.Children.Add(catalogCount);body.Children.Add(scope);
    body.Children.Add(list);viewGuide=MakeViewGuide();body.Children.Add(viewGuide);

    var update=new StackPanel();
    update.Children.Add(Text("Обновления",17,"HubText",true));
    StyleText(notice,13,"HubDim",false);update.Children.Add(notice);
    notice.Text=HubUpdate.Online?"Hub проверяет подпись и ждёт следующего запуска.":"Hub принимает подписанные локальные обновления. Проверка также покажет свежие версии на GitHub.";
    var ops=new WrapPanel{Margin=new Thickness(0,5,0,0)};
    check=Btn("Проверить обновления",async()=>await CheckUpdates(true),true);ops.Children.Add(check);
    automatic.Content="Автообновление Hub";automatic.IsChecked=HubUpdate.Enabled(root);
    automatic.VerticalAlignment=VerticalAlignment.Center;automatic.Margin=new Thickness(10,4,0,4);
    automatic.SetResourceReference(Control.ForegroundProperty,"HubText");ops.Children.Add(automatic);
    update.Children.Add(ops);
    body.Children.Add(Frame(update,new Thickness(14,10,14,12)));
    automatic.Click+=(s,e)=>{
      try{
        HubUpdate.SetEnabled(root,automatic.IsChecked==true);
        if(automatic.IsChecked!=true&&running!=null)running.Cancel();
        notice.Text=automatic.IsChecked==true?"Автообновление Hub включено.":"Автообновление Hub выключено.";
      }catch{automatic.IsChecked=HubUpdate.Enabled(root);notice.Text="Не удалось сохранить настройку.";}
    };
    search.TextChanged+=(s,e)=>Render();
    filter.SelectionChanged+=(s,e)=>Render();
    PreviewKeyDown+=(s,e)=>{
      if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();e.Handled=true;}
      else if(e.Key==Key.Escape&&search.IsKeyboardFocusWithin&&search.Text.Length>0){search.Clear();e.Handled=true;}
    };
    LoadCatalog();Render();
    timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromSeconds(15)};
    timer.Tick+=async(s,e)=>{
      timer.Stop();if(!closing&&automatic.IsChecked==true)await CheckUpdates(false);
      if(!closing){timer.Interval=TimeSpan.FromHours(4);timer.Start();}
    };
    if(!test)Loaded+=(s,e)=>timer.Start();
    Closed+=(s,e)=>{closing=true;timer.Stop();if(running!=null)running.Cancel();if(installing!=null)installing.Cancel();};
  }
  static void StyleText(TextBlock t,double size,string tone,bool bold){
    t.FontSize=size;t.FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal;t.TextWrapping=TextWrapping.Wrap;
    t.SetResourceReference(TextBlock.ForegroundProperty,tone);
  }
  static TextBlock Text(string text,double size,string tone,bool bold){
    var t=new TextBlock{Text=text,Margin=new Thickness(0,2,0,2)};StyleText(t,size,tone,bold);return t;
  }
  Button Btn(string label,Action callback,bool primary=false){
    var b=new Button{Content=label,MinHeight=36,Padding=new Thickness(12,7,12,7),Margin=new Thickness(6,2,0,2)};
    b.Style=(Style)FindResource(primary?"HubPrimary":"HubButton");b.Click+=(s,e)=>callback();return b;
  }
  static Border Frame(UIElement child,Thickness padding){
    var f=new Border{Child=child,Padding=padding,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14),Margin=new Thickness(0,0,0,8)};
    f.SetResourceReference(Border.BackgroundProperty,"HubCard");f.SetResourceReference(Border.BorderBrushProperty,"HubBorder");return f;
  }


  async Task InstallTool(ToolEntry entry) {
    if(closing||installing!=null)return;
    var c=new CancellationTokenSource();installing=c;downloading=entry.Name;downloadStatus="Скачиваю…";
    notice.Text="Скачиваю "+entry.Name+" "+ToolInstaller.KnownVersion(entry.Name)+" и проверяю пакет…";Render();
    try{
      var progress=new Progress<string>(message=>{
        if(closing||c.IsCancellationRequested||installing!=c)return;
        downloadStatus=message;
        if(downloadText!=null)downloadText.Text=message;
      });
      await Task.Run(()=>ToolInstaller.Install(root,entry.Name,c.Token,progress),c.Token);
      if(!closing&&!c.IsCancellationRequested){
        LoadCatalog();
        notice.Text=entry.Extension?"View скачан. Осталось подключить его в браузере.":entry.Name+" готов. Нажми «Открыть».";
        if(entry.Extension){
          var view=tools.FirstOrDefault(t=>t.Extension);
          if(view!=null&&view.Available)OpenViewGuide(view.Target,true);
        }
      }
    }catch(Exception e){if(!closing)notice.Text=c.IsCancellationRequested?"Загрузка отменена; установленные приложения не изменились.":"Не удалось установить "+entry.Name+": "+e.Message;}
    finally{installing=null;downloading=null;downloadText=null;c.Dispose();if(!closing)Render();}
  }
  void SelectLocal(ToolEntry entry){
    var picker=new Microsoft.Win32.OpenFileDialog{
      Title=entry.Extension?"Выбери manifest.json в папке View":"Выбери "+entry.Name+".exe",
      Filter=entry.Extension?"Манифест View|manifest.json":entry.Name+"|"+entry.Name+".exe",
      CheckFileExists=true,Multiselect=false
    };
    if(picker.ShowDialog(this)!=true)return;
    if(!Catalog.UseSelected(entry,picker.FileName)){notice.Text="Этот файл не подходит для "+entry.Name+".";return;}
    try {File.WriteAllText(Path.Combine(root,entry.Name+".path"),picker.FileName);LoadCatalog();Render();}
    catch{notice.Text="Не удалось сохранить расположение приложения.";}
  }
  void ForgetLocal(ToolEntry entry){
    try {File.Delete(Path.Combine(root,entry.Name+".path"));LoadCatalog();Render();}
    catch{notice.Text="Не удалось сбросить расположение приложения.";}
  }
  void LoadCatalog(){tools=ReadCatalog(root,docs,desk,local);}
  static ToolEntry[] ReadCatalog(string root,string docs,string desk,string local){
    var result=Catalog.Read(docs,desk,local);
    foreach(var tool in result){
      if(tool.Available)continue;
      string tag;
      var installed=ToolInstaller.Installed(root,tool.Name,out tag);
      if(installed!=null&&Catalog.UseSelected(tool,installed)){
        tool.Managed=true;tool.Version=Catalog.Parse(tag)??tool.Version;
        var version=Catalog.Pretty(tool.Version);
        tool.VersionLabel=(tool.Extension?"Файлы расширения":"Установлено в Hub")+(version==null?"":" · "+version);
      }
    }
    Catalog.ReadSelections(result,root);
    return result;
  }
  static Version PinnedUpdate(ToolEntry tool){
    var pin=tool.Managed?Catalog.Parse(ToolInstaller.KnownVersion(tool.Name)):null;
    return Catalog.AvailableUpdate(tool,pin)?pin:null;
  }
  string EmptyMessage(CatalogFilter mode,string[] query){
    if(query.Length>0)return "Ничего не найдено с этим фильтром.";
    if(mode==CatalogFilter.Local)return "На этом ПК пока нет приложений из каталога.";
    if(mode==CatalogFilter.Download)return "Все приложения уже найдены на этом ПК.";
    if(mode==CatalogFilter.Updates){
      if(!checkedVersions.Values.Any(v=>v!=null))return "Нажми «Проверить обновления», чтобы сравнить версии.";
      return "Среди проверенных приложений новых версий не найдено.";
    }
    return "Ничего не найдено.";
  }
  void Render(){
    list.Children.Clear();downloadText=null;
    var q=Catalog.Terms(search.Text);
    var mode=(CatalogFilter)Math.Max(0,filter.SelectedIndex);
    var entries=tools??new ToolEntry[0];
    foreach(var tool in entries){
      Version latest;bool hasStatus=checkedVersions.TryGetValue(tool.Name,out latest);
      Version pin=PinnedUpdate(tool);
      bool newer=Catalog.AvailableUpdate(tool,latest)||pin!=null;
      bool visible=mode==CatalogFilter.All||mode==CatalogFilter.Local&&tool.Available||
        mode==CatalogFilter.Download&&!tool.Available&&ToolInstaller.KnownVersion(tool.Name)!=null||
        mode==CatalogFilter.Updates&&newer;
      if(downloading!=tool.Name&&(!visible||!Catalog.Matches(tool,q)))continue;
      var row=new DockPanel{LastChildFill=true};
      var iconText=new TextBlock{Text=tool.Glyph,FontSize=22,Foreground=B(tool.Accent),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
      var tile=new Border{Width=39,Height=39,CornerRadius=new CornerRadius(10),Child=iconText,Margin=new Thickness(0,1,11,0),VerticalAlignment=VerticalAlignment.Center};
      tile.SetResourceReference(Border.BackgroundProperty,"HubButtonBg");
      DockPanel.SetDock(tile,Dock.Left);row.Children.Add(tile);
      var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
      var main=Btn(!tool.Available?"Скачать":tool.Extension?"Настроить":"Открыть",async()=>{if(tool.Available)Launch(tool);else await InstallTool(tool);},true);
      if(!tool.Available){main.IsEnabled=installing==null;main.ToolTip="Скачать проверенную версию "+ToolInstaller.KnownVersion(tool.Name);}
      var adjust=new ContextMenu();
      var select=new MenuItem{Header=tool.Extension?"Выбрать папку View":"Выбрать файл…" };
      select.Click+=(a,b)=>SelectLocal(tool);adjust.Items.Add(select);
      var reset=new MenuItem{Header="Сбросить выбранный путь"};
      reset.Click+=(a,b)=>ForgetLocal(tool);adjust.Items.Add(reset);
      main.ContextMenu=adjust;
      if(tool.Extension)main.ToolTip="Показать шаги установки View для Chrome или Edge";
      if(downloading==tool.Name)actions.Children.Add(Btn("Отменить",()=>{if(installing!=null)installing.Cancel();}));
      else if(pin!=null){
        var update=Btn("Обновить",async()=>await InstallTool(tool));
        update.IsEnabled=installing==null;update.ToolTip="Скачать проверенную версию "+Catalog.Pretty(pin)+" в отдельную папку";
        actions.Children.Add(update);
        var releases=new MenuItem{Header="Релизы на GitHub"};
        releases.Click+=(a,b)=>OpenUrl(tool.ReleasePage);adjust.Items.Add(releases);
      }
      else if(tool.ReleasePage!=null)actions.Children.Add(Btn(newer?"Что нового":"Релизы",()=>OpenUrl(tool.ReleasePage)));
      actions.Children.Add(main);DockPanel.SetDock(actions,Dock.Right);row.Children.Add(actions);
      var text=new StackPanel{Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
      text.Children.Add(Text(tool.Name+" · "+tool.Subtitle,14,"HubText",true));

      var badge=pin!=null?"можно обновить до "+Catalog.Pretty(pin):hasStatus?Catalog.ReleaseStatus(tool,latest):null;
      var detail=Text(downloading==tool.Name?downloadStatus:badge!=null?tool.VersionLabel+"  ·  "+badge:tool.VersionLabel,12,newer?"HubAccent":"HubDim",false);
      if(downloading==tool.Name)downloadText=detail;
      text.Children.Add(detail);
      row.Children.Add(text);
      var card=Frame(row,new Thickness(13,9,12,9));card.Tag=tool.Name;list.Children.Add(card);
    }
    int visibleCount=list.Children.Count;
    catalogCount.Text="Показано "+visibleCount+" из "+entries.Length;
    if(visibleCount==0)list.Children.Add(Text(EmptyMessage(mode,q),14,"HubDim",false));
  }

  readonly Border viewGuide;
  readonly TextBox viewPath=new TextBox();
  readonly TextBlock viewHint=new TextBlock();
  Border MakeViewGuide(){
    var p=new StackPanel();
    p.Children.Add(Text("Настроить View",17,"HubText",true));
    p.Children.Add(Text("1. Открой chrome://extensions или edge://extensions.",13,"HubDim",false));
    p.Children.Add(Text("2. Включи режим разработчика и нажми «Загрузить распакованное расширение».",13,"HubDim",false));
    p.Children.Add(Text("3. Выбери папку ниже. Открой видео и нажми Alt+Shift+P.",13,"HubDim",false));
    viewPath.IsReadOnly=true;viewPath.Style=(Style)FindResource("HubInput");
    viewPath.Margin=new Thickness(0,7,0,4);viewPath.Padding=new Thickness(8,6,8,6);
    System.Windows.Automation.AutomationProperties.SetName(viewPath,"Путь к папке View");
    p.Children.Add(viewPath);
    var actions=new WrapPanel();
    actions.Children.Add(Btn("Скопировать путь",()=>{
      try{Clipboard.SetText(viewPath.Text);viewHint.Text="Путь скопирован.";}
      catch(System.Runtime.InteropServices.ExternalException){viewHint.Text="Буфер занят: выдели путь и нажми Ctrl+C.";}
    },true));
    actions.Children.Add(Btn("Открыть папку",()=>{
      LoadCatalog();var candidate=tools.FirstOrDefault(x=>x.Name=="View");
      try{
        if(candidate==null||!candidate.Available)throw new IOException();
        Process.Start(new ProcessStartInfo(candidate.Target){UseShellExecute=true});
      }catch{viewHint.Text="Не удалось открыть папку View. Обнови список.";}
    }));
    actions.Children.Add(Btn("Готово",()=>viewGuide.Visibility=Visibility.Collapsed));
    p.Children.Add(actions);
    StyleText(viewHint,12,"HubDim",false);p.Children.Add(viewHint);
    var guide=Frame(p,new Thickness(14,10,14,12));guide.Visibility=Visibility.Collapsed;return guide;
  }
  void OpenViewGuide(string folder,bool scroll){
    if(String.IsNullOrEmpty(folder))return;
    viewPath.Text=folder;
    viewHint.Text="Для Dota включи «Окно без рамки».";
    viewGuide.Visibility=Visibility.Visible;
    if(scroll){Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>viewGuide.BringIntoView()));}
  }

  void OpenUrl(string uri){
    try{Process.Start(new ProcessStartInfo(uri){UseShellExecute=true});}
    catch{notice.Text="Не удалось открыть браузер.";}
  }
  void Launch(ToolEntry entry){
    LoadCatalog();var safe=tools.FirstOrDefault(t=>t.Name==entry.Name);
    if(safe==null||!safe.Available){notice.Text="Приложение не найдено. Проверь папку установки.";LoadCatalog();Render();return;}
    try{
      if(safe.Extension){OpenViewGuide(safe.Target,true);return;}
      var start=new ProcessStartInfo(safe.Target){UseShellExecute=true};
      start.WorkingDirectory=Path.GetDirectoryName(safe.Target);
      Process.Start(start);

    }catch{notice.Text="Не удалось открыть "+safe.Name+".";}
  }
  async Task CheckUpdates(bool manual){
    if(closing||running!=null)return;
    var ct=new CancellationTokenSource();running=ct;check.IsEnabled=false;
    if(manual)notice.Text="Проверяю версии…";
    try{
      var status=await Task.Run(()=>HubUpdate.Check(root,ct.Token,manual),ct.Token);
      if(closing||ct.IsCancellationRequested)return;
      if(manual||status.IndexOf("загружен",StringComparison.Ordinal)>=0)notice.Text=status;
    }catch(Exception){if(manual&&!closing&&!ct.IsCancellationRequested)notice.Text="Не удалось проверить обновление Hub.";}
    try{
      if(manual&&!closing&&!ct.IsCancellationRequested){
        var repoTools=tools.Where(t=>t.Repo!=null).ToArray();
        var versions=await Task.WhenAll(repoTools.Select(t=>Task.Run(()=>{try{return Catalog.Latest(t.Repo,ct.Token);}catch{return null;}},ct.Token)));
        if(!closing&&!ct.IsCancellationRequested){
          for(int i=0;i<repoTools.Length;i++){
            var item=repoTools[i];var version=versions[i];
            checkedVersions[item.Name]=version;
          }
          Render();
        }
      }
    }catch(OperationCanceledException){}
    finally{running=null;ct.Dispose();if(!closing)check.IsEnabled=true;}
  }
  string[] VisibleCards(){return list.Children.OfType<Border>().Select(x=>x.Tag as string).ToArray();}
  void AssertCards(params string[] names){
    if(!VisibleCards().SequenceEqual(names)||catalogCount.Text!="Показано "+names.Length+" из 5")
      throw new Exception("Filter selection "+filter.SelectedIndex+": got "+String.Join(",",VisibleCards()));
  }
  void VerifyFilters(string dir){
    var saved=tools;
    var fixture=Path.Combine(dir,"filter-fixture-"+Guid.NewGuid().ToString("N"));
    var profile=Path.Combine(fixture,"isolated-profile");
    var missing=Path.Combine(profile,"absent");
    var oldView=Path.Combine(profile,@"tools\View\v0.1.2\extension\manifest.json");
    var oldBlink=Path.Combine(profile,@"tools\Blink\v9.1.1\Blink\Blink.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(oldView));
    File.WriteAllText(oldView,"{\"name\":\"View\",\"version\":\"0.1.2\",\"manifest_version\":3}");
    Directory.CreateDirectory(Path.GetDirectoryName(oldBlink));
    File.Copy(Assembly.GetExecutingAssembly().Location,oldBlink);
    string oldTag;
    if(ToolInstaller.Installed(profile,"Blink",out oldTag)!=oldBlink||oldTag!="v9.1.1")
      throw new Exception("Previous Blink package disappeared");
    tools=ReadCatalog(profile,missing,missing,missing);
    try{
      var view=tools.Single(x=>x.Name=="View");var blink=tools.Single(x=>x.Name=="Blink");
      if(!view.Managed||view.Version!=new Version(0,1,2,0)||PinnedUpdate(view)!=new Version(0,1,3,0)||
         !blink.Managed||blink.Version!=new Version(9,1,1,0)||PinnedUpdate(blink)!=new Version(9,1,2,0))
        throw new Exception("Read old managed package and version");
      checkedVersions["Slot"]=new Version(1,3,36,0);
      Render();AssertCards("Slot","Sync","Link","View","Blink");
      filter.SelectedIndex=(int)CatalogFilter.Local;AssertCards("View","Blink");
      filter.SelectedIndex=(int)CatalogFilter.Download;AssertCards("Slot","Sync","Link");
      search.Text="браузера";AssertCards();
      downloading="View";downloadStatus="Проверяю пакет…";Render();AssertCards("View");
      if(downloadText==null||downloadText.Text!=downloadStatus)throw new Exception("Download must remain easy to cancel");
      downloading=null;search.Clear();AssertCards("Slot","Sync","Link");
      filter.SelectedIndex=(int)CatalogFilter.Updates;AssertCards("View","Blink");
      search.Text="браузера";AssertCards("View");
      search.Clear();
      var newest=Path.Combine(profile,@"tools\View\v0.1.3\extension\manifest.json");
      Directory.CreateDirectory(Path.GetDirectoryName(newest));
      File.WriteAllText(newest,"{\"name\":\"View\",\"version\":\"0.1.3\",\"manifest_version\":3}");
      tools=ReadCatalog(profile,missing,missing,missing);
      if(!File.Exists(oldView)||tools.Single(x=>x.Name=="View").Version!=new Version(0,1,3,0))
        throw new Exception("Verified update did not preserve previous package");
      Render();AssertCards("Blink");
      var external=Path.Combine(fixture,@"user-chosen\extension\manifest.json");
      Directory.CreateDirectory(Path.GetDirectoryName(external));
      File.Copy(oldView,external);
      File.WriteAllText(Path.Combine(profile,"View.path"),external);
      tools=ReadCatalog(profile,missing,missing,missing);
      if(tools.Single(x=>x.Name=="View").Managed)throw new Exception("User-selected path marked Hub-managed");
      Render();AssertCards("Blink");
      checkedVersions["View"]=new Version(0,1,3,0);Render();AssertCards("View","Blink");
      filter.ApplyTemplate();
      if(filter.Template.FindName("OpenToggle",filter)==null)throw new Exception("Filter picker template");
      foreach(var width in new[]{460,790}){
        body.Measure(new Size(width,1200));body.Arrange(new Rect(0,0,width,body.DesiredSize.Height));
        if(filter.ActualWidth<150||filter.ActualWidth>width||search.ActualWidth<90)throw new Exception("Responsive filter");
      }
    }finally{
      downloading=null;checkedVersions.Clear();tools=saved;search.Clear();
      filter.SelectedIndex=(int)CatalogFilter.All;Render();
    }
  }

  public void Verify(string directory){
    if(tools.Length!=5||!tools.Select(x=>x.Name).SequenceEqual(new[]{"Slot","Sync","Link","View","Blink"}))throw new Exception("Catalog");
    if(Catalog.LatestFrom("{\"tag_name\":\"v0.1.10\"}")!=new Version(0,1,10,0)||Catalog.LatestFrom("{\"tag_name\":\"bad\"}")!=null)throw new Exception("Release parser");
    if(HubUpdate.ExactRelease(new Version(0,1,7,0))!="https://github.com/uvi0n/Hub/releases/download/v0.1.7/"||HubUpdate.ExactRelease(new Version(0,1,7,8))!=null)throw new Exception("Exact update URLs");
    if(list.Children.Count!=5||Icon==null)throw new Exception("Cards or embedded logo");
    downloading="Sync";downloadStatus="Проверяю пакет…";Render();
    if(downloadText==null||downloadText.Text!=downloadStatus)throw new Exception("Download progress row");
    downloading=null;Render();
    OpenViewGuide(@"C:\Fixture\View\extension",false);
    if(viewGuide.Visibility!=Visibility.Visible||viewPath.Text!=@"C:\Fixture\View\extension"||!viewPath.IsReadOnly)throw new Exception("View guide");
    foreach(var width in new[]{460,790}){
      body.Measure(new Size(width,1200));body.Arrange(new Rect(0,0,width,body.DesiredSize.Height));
      if(viewGuide.ActualWidth>width||search.ActualWidth<90)throw new Exception("Responsive View guide");
    }
    search.Text="браузера";if(list.Children.Count!=1||!(list.Children[0] is Border))throw new Exception("Search");
    search.Clear();if(list.Children.Count!=5)throw new Exception("Search clear");
    foreach(var test in new[]{"АйФоН","ютуб DOTA","виджеты обои","удалёнка anydesk"}){
      search.Text=test;if(list.Children.Count!=1||!(list.Children[0] is Border))throw new Exception("Search alias "+test);
    }
    search.Text="фывапрол";if(list.Children.Count!=1||!(list.Children[0] is TextBlock))throw new Exception("No matches");
    search.Clear();
    var fixture=new ToolEntry("Slot","Test","?","#FFFFFF","Slot"){Target="fixture",Version=new Version(1,3,35,0)};
    if(Catalog.ReleaseStatus(fixture,new Version(1,3,35,0))!="актуально"||
       Catalog.ReleaseStatus(fixture,new Version(1,3,34,0))!="у тебя новее"||
       Catalog.ReleaseStatus(fixture,new Version(1,3,37,0))!="есть обновление 1.3.37"||
       Catalog.ReleaseStatus(fixture,new Version(1,3,36,0))!="релиз на проверке"||
       Catalog.AvailableUpdate(fixture,new Version(1,3,36,0)))throw new Exception("Release status guard");
    VerifyFilters(directory);
    body.Measure(new Size(790,900));body.Arrange(new Rect(0,0,790,body.DesiredSize.Height));body.UpdateLayout();
    check.ApplyTemplate();if(check.Template.FindName("Surface",check)==null)throw new Exception("Style");
    var bitmap=new RenderTargetBitmap(790,(int)Math.Ceiling(body.DesiredSize.Height),96,96,PixelFormats.Pbgra32);
    bitmap.Render(body);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
    using(var f=File.Create(Path.Combine(directory,"hub-preview.png")))png.Save(f);
    File.WriteAllText(Path.Combine(directory,"hub-test.txt"),"PASS: five tools, search, usage filters, pinned upgrade visibility and legacy fallbacks, hidden WPF cards and theme.\n"+String.Join("\n",tools.Select(x=>x.Name+": "+x.Available+" "+x.VersionLabel)));
  }
}
