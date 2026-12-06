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
using System.Windows.Shell;

[assembly: AssemblyTitle("Hub")]
[assembly: AssemblyProduct("Hub")]
[assembly: AssemblyVersion("0.1.18.0")]
[assembly: AssemblyFileVersion("0.1.18.0")]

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
        foreach(var name in new[]{"Slot","Sync","Link","View","Blink","Mix","Space","Preset"}){
          string installed=ToolInstaller.Install(dir,name,CancellationToken.None);
          if(installed!=ToolInstaller.Installed(dir,name))throw new IOException(name+" not installed");
          if(installed!=ToolInstaller.Install(dir,name,CancellationToken.None))throw new IOException(name+" installed twice");
        }
        foreach(var name in new[]{"../bad.exe","a/../../bad.exe","/bad.exe","ok/CON.txt","ok/bad.txt:stream"}){
          bool rejected=false;try{ToolInstaller.EntryPath(dir,name);}catch(IOException){rejected=true;}
          if(!rejected)throw new IOException("Unsafe zip entry accepted.");
        }
        File.WriteAllText(Path.Combine(dir,"installer-test.txt"),"PASS: eight official downloads, pinned hashes, safe extraction, retry, and traversal guards.");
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
  static readonly IDictionary<string,BitmapSource> CardIcons=LoadCardIcons();
  static IDictionary<string,BitmapSource> LoadCardIcons(){
    var result=new Dictionary<string,BitmapSource>(StringComparer.Ordinal);
    foreach(var filename in new[]{"Slot.png","Sync.ico","Link.ico","View.png","Blink.ico","Mix.png","Space.ico","Preset.ico"}){
      using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Hub.AppIcon."+filename)){
        if(stream==null)throw new IOException("Missing embedded project icon: "+filename);
        var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var frame=decoder.Frames.OrderByDescending(x=>Math.Min(x.PixelWidth,x.PixelHeight)).First();
        if(Math.Min(frame.PixelWidth,frame.PixelHeight)<24)throw new IOException("Project icon is too small: "+filename);
        if(frame.CanFreeze)frame.Freeze();
        result.Add(Path.GetFileNameWithoutExtension(filename),frame);
      }
    }
    return result;
  }
  readonly string root, docs, desk, local, toolRoot;
  readonly StackPanel body=new StackPanel{Margin=new Thickness(25,16,25,22)};
  readonly StackPanel list=new StackPanel();
  readonly StackPanel externalList=new StackPanel{Margin=new Thickness(0,22,0,9)};
  readonly StackPanel previewContent=new StackPanel();
  readonly Border preview;
  readonly WrapPanel recovery=new WrapPanel{Margin=new Thickness(0,0,0,7)};
  readonly HashSet<string> launching=new HashSet<string>(StringComparer.Ordinal);
  CancellationTokenSource readingNotes;
  string recoveryApp;
  readonly TextBlock notice=new TextBlock();
  readonly TextBox search=new TextBox();
  readonly ComboBox filter=new ComboBox();
  readonly Button check,refresh,updateAll,settingsButton;
  readonly StackPanel footerActions=new StackPanel{Orientation=Orientation.Horizontal};
  readonly Border settings;
  readonly ComboBox themePicker=new ComboBox();
  readonly Button[] filters=new Button[2];
  StackPanel responsiveFilters;
  Grid responsiveSearch;
  bool changingTheme,lightTheme;
  readonly CheckBox automatic=new CheckBox(), automaticTools=new CheckBox();
  readonly DispatcherTimer timer;
  CancellationTokenSource running,installing;
  string downloading, downloadStatus;
  TextBlock downloadText;
  bool closing, wideCards=true;
  ToolEntry[] tools;
  readonly Dictionary<string,Version> checkedVersions=new Dictionary<string,Version>(StringComparer.Ordinal);
  readonly string[] keys={"HubWindow","HubCard","HubInputBg","HubButtonBg","HubBorder","HubText","HubDim","HubAccent","HubOnAccent","HubStop","HubSelected","HubHover"};
  readonly string[] colors={"#1B1C1E","#242527","#1B1C1E","#282A2D","#393B3E","#F1F2F4","#A5A9B0","#A6D9CD","#14241F","#FFC0C8","#36383B","#18FFFFFF"};
  readonly string[] lightColors={"#F5F6F7","#FFFFFF","#FFFFFF","#F0F1F2","#D0D4D8","#1B2024","#555F66","#A6D9CD","#14241F","#F8BCC5","#E0E6E7","#10000000"};
  const string ThemeFile="appearance.txt";
  static bool ReadLightTheme(string folder){
    try{
      var file=new FileInfo(Path.Combine(folder,ThemeFile));
      return file.Exists&&file.Length<=16&&(file.Attributes&FileAttributes.ReparsePoint)==0&&
        String.Equals(File.ReadAllText(file.FullName).Trim(),"light",StringComparison.Ordinal);
    }catch{return false;}
  }
  static void SaveLightTheme(string folder,bool light){
    var file=Path.Combine(folder,ThemeFile);
    if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected appearance file");
    var temp=Path.Combine(folder,ThemeFile+"."+Guid.NewGuid().ToString("N")+".tmp");
    try{
      using(var stream=new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))stream.Write(light?"light":"dark");
      if(File.Exists(file)) File.Replace(temp,file,null); else File.Move(temp,file);
    }finally{if(File.Exists(temp))File.Delete(temp);}
  }
  void PaintTheme(bool light){
    lightTheme=light;
    var active=light?lightColors:colors;
    for(int i=0;i<keys.Length;i++)Resources[keys[i]]=B(active[i]);
  }
  void ApplyThemeChoice(){
    if(changingTheme||themePicker.SelectedIndex<0)return;
    var next=themePicker.SelectedIndex==1;
    if(next==lightTheme)return;
    try{SaveLightTheme(root,next);PaintTheme(next);}
    catch{
      changingTheme=true;themePicker.SelectedIndex=lightTheme?1:0;changingTheme=false;
      notice.Text="Не удалось сохранить тему.";
    }
  }

  public MainPanel(string root,bool test,bool isolated=false) {
    this.root=root;
    docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    desk=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if(isolated)docs=desk=local=Path.Combine(root,"fixture-only");
    toolRoot=test||Directory.Exists(Path.Combine(root,"tools"))?root:Path.Combine(local,"Programs","Hub");
    Title="Hub · Мои приложения"; Width=692; Height=590; MinWidth=320; MinHeight=330;
    WindowStartupLocation=WindowStartupLocation.CenterScreen; UseLayoutRounding=true;
    FontFamily=new FontFamily("Segoe UI"); FontSize=13;
    using(var res=Assembly.GetExecutingAssembly().GetManifestResourceStream("Hub.Themes.xaml"))
      Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(res));
    PaintTheme(ReadLightTheme(root));
    SetResourceReference(BackgroundProperty,"HubWindow");
    body.SetResourceReference(Panel.BackgroundProperty,"HubWindow");
    WindowStyle=WindowStyle.None;
    WindowChrome.SetWindowChrome(this,new WindowChrome{CaptionHeight=40,CornerRadius=new CornerRadius(10),ResizeBorderThickness=new Thickness(12),GlassFrameThickness=new Thickness(0),UseAeroCaptionButtons=false});
    var shell=new DockPanel{LastChildFill=true};shell.SetResourceReference(Panel.BackgroundProperty,"HubWindow");
    var caption=new DockPanel{Height=40};
    caption.SetResourceReference(Panel.BackgroundProperty,"HubWindow");
    DockPanel.SetDock(caption,Dock.Top);shell.Children.Add(caption);
    foreach(var key in new[]{"Закрыть","Развернуть","Свернуть"}){
      var cmd=key;var action=Btn(cmd=="Закрыть"?"×":cmd=="Развернуть"?"□":"−",()=>{
        if(cmd=="Закрыть")Close();
        else if(cmd=="Свернуть")SystemCommands.MinimizeWindow(this);
        else if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
      });
      action.Margin=new Thickness(1,6,2,6);action.Padding=new Thickness(2);action.Width=30;action.MinHeight=25;
      action.Background=Brushes.Transparent;action.BorderBrush=Brushes.Transparent;
      action.ToolTip=cmd;System.Windows.Automation.AutomationProperties.SetName(action,cmd);
      WindowChrome.SetIsHitTestVisibleInChrome(action,true);
      DockPanel.SetDock(action,Dock.Right);caption.Children.Add(action);
    }
    using(var logo=Assembly.GetExecutingAssembly().GetManifestResourceStream("Hub.Brand.png")){
      Icon=BitmapFrame.Create(logo,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
    }
    var brand=new Image{Source=Icon,Width=22,Height=22,Margin=new Thickness(12,0,8,0),VerticalAlignment=VerticalAlignment.Center};
    DockPanel.SetDock(brand,Dock.Left);caption.Children.Add(brand);
    var captionLabel=Text("Hub · Приложения",12,"HubText",true);
    captionLabel.VerticalAlignment=VerticalAlignment.Center;caption.Children.Add(captionLabel);
    var footer=new DockPanel{Margin=new Thickness(15,9,15,9),LastChildFill=true};
    footer.SetResourceReference(Panel.BackgroundProperty,"HubWindow");
    var footerBorder=new Border{Child=footer,BorderThickness=new Thickness(0,1,0,0)};
    footerBorder.SetResourceReference(Border.BorderBrushProperty,"HubBorder");
    DockPanel.SetDock(footerBorder,Dock.Bottom);shell.Children.Add(footerBorder);
    DockPanel.SetDock(footerActions,Dock.Right);footer.Children.Add(footerActions);
    var footerStatus=new DockPanel{Margin=new Thickness(7,0,5,0),VerticalAlignment=VerticalAlignment.Center};
    var indicator=new System.Windows.Shapes.Ellipse{Width=7,Height=7,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
    indicator.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"HubAccent");
    DockPanel.SetDock(indicator,Dock.Left);footerStatus.Children.Add(indicator);footerStatus.Children.Add(notice);
    footer.Children.Add(footerStatus);
    shell.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
    var windowFrame=new Border{Child=shell,BorderThickness=new Thickness(1)};
    windowFrame.SetResourceReference(Border.BorderBrushProperty,"HubBorder");
    Content=windowFrame;

    var heading=new DockPanel{Margin=new Thickness(0,0,0,2)};
    settingsButton=Btn("⚙",ToggleSettings);
    settingsButton.Width=35;settingsButton.MinHeight=34;settingsButton.Padding=new Thickness(2);settingsButton.FontSize=16;
    settingsButton.ToolTip="Настройки Hub";
    System.Windows.Automation.AutomationProperties.SetName(settingsButton,"Настройки Hub");
    System.Windows.Automation.AutomationProperties.SetAutomationId(settingsButton,"HubSettings");
    DockPanel.SetDock(settingsButton,Dock.Right);heading.Children.Add(settingsButton);
    var title=Text("Приложения",32,"HubText",true);title.TextWrapping=TextWrapping.NoWrap;heading.Children.Add(title);
    body.Children.Add(heading);
    body.Children.Add(Text("Твои утилиты в одном месте.",13,"HubDim",false));

    var controls=new DockPanel{Margin=new Thickness(0,16,0,10),Name="CatalogControls"};
    var filterStrip=new StackPanel{Orientation=Orientation.Horizontal};
    for(int i=0;i<filters.Length;i++){
      int index=i;
      var chip=Btn(new[]{"Все","Установленные"}[i],()=>filter.SelectedIndex=index);
      chip.MinHeight=30;chip.Padding=new Thickness(8,3,8,3);chip.Margin=new Thickness(0,2,4,2);
      chip.ToolTip=new[]{"Все приложения","Установленные приложения"}[i];
      System.Windows.Automation.AutomationProperties.SetName(chip,(string)chip.ToolTip);
      filterStrip.Children.Add(chip);filters[i]=chip;
    }
    DockPanel.SetDock(filterStrip,Dock.Left);controls.Children.Add(filterStrip);
    search.Style=(Style)FindResource("HubInput");search.MaxLength=80;search.ToolTip="Поиск по названию или назначению · Ctrl+F";
    search.MinHeight=32;search.Padding=new Thickness(30,5,31,5);
    System.Windows.Automation.AutomationProperties.SetName(search,"Поиск приложений");
    var searchGroup=new Grid{Width=180,HorizontalAlignment=HorizontalAlignment.Right};
    searchGroup.Children.Add(search);
    var magnifier=LineIcon("M7,6 A4,4 0 1 1 6.99,6 M10,13 L14,17","HubDim");
    magnifier.Margin=new Thickness(10,0,0,0);magnifier.HorizontalAlignment=HorizontalAlignment.Left;magnifier.VerticalAlignment=VerticalAlignment.Center;
    searchGroup.Children.Add(magnifier);
    var prompt=Text("Поиск",12,"HubDim",false);
    prompt.Margin=new Thickness(30,0,9,0);prompt.VerticalAlignment=VerticalAlignment.Center;prompt.IsHitTestVisible=false;
    searchGroup.Children.Add(prompt);
    var clear=Btn("×",()=>{search.Clear();search.Focus();});
    clear.HorizontalAlignment=HorizontalAlignment.Right;clear.VerticalAlignment=VerticalAlignment.Center;
    clear.Padding=new Thickness(6,0,6,0);clear.MinHeight=22;clear.Margin=new Thickness(0,0,5,0);
    clear.ToolTip="Очистить поиск · Esc";clear.Visibility=Visibility.Collapsed;
    System.Windows.Automation.AutomationProperties.SetName(clear,"Очистить поиск");
    searchGroup.Children.Add(clear);
    search.TextChanged+=(a,b)=>clear.Visibility=search.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
    search.TextChanged+=(a,b)=>prompt.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    controls.Children.Add(searchGroup);body.Children.Add(controls);
    responsiveFilters=filterStrip;responsiveSearch=searchGroup;
    filter.ItemsSource=new[]{"Все приложения","На этом ПК","Можно скачать","С обновлением"};
    filter.SelectedIndex=(int)CatalogFilter.All;
    viewGuide=MakeViewGuide();

    var update=new StackPanel();
    update.Children.Add(Text("Автоматические обновления",17,"HubText",true));
    StyleText(notice,12,"HubDim",false);notice.Text="Готов к проверке";
    notice.TextWrapping=TextWrapping.NoWrap;notice.TextTrimming=TextTrimming.CharacterEllipsis;
    notice.SetBinding(FrameworkElement.ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=notice});
    var ops=new WrapPanel{Margin=new Thickness(0,5,0,0)};
    check=Btn("Проверить все",async()=>await CheckUpdates(true));
    updateAll=Btn("Обновить все",async()=>await ShowUpdatePreview(null),true);
    footerActions.Children.Add(updateAll);footerActions.Children.Add(check);
    refresh=Btn("Обновить список",()=>{LoadCatalog();Render();});
    refresh.ToolTip="Обновить список установленных приложений";
    updateAll.ToolTip="Обновить приложения, скачанные через Hub, из проверенных пакетов.";ToolTipService.SetShowOnDisabled(updateAll,true);
    automaticTools.Content="Автообновление приложений Hub";
    automaticTools.IsChecked=ToolsAutoEnabled(root);
    automaticTools.VerticalAlignment=VerticalAlignment.Center;automaticTools.Margin=new Thickness(10,4,0,4);
    automaticTools.SetResourceReference(Control.ForegroundProperty,"HubText");
    automaticTools.ToolTip="Проверять версии в открытом Hub. Обновлять только установленные через Hub проверенные пакеты.";
    ops.Children.Add(automaticTools);
    automaticTools.Click+=(s,e)=>{
      try{
        string marker=Path.Combine(root,"tools-auto-enabled");
        if(automaticTools.IsChecked==true){if(!ToolsAutoEnabled(root))using(File.Open(marker,FileMode.CreateNew,FileAccess.Write)){} }else File.Delete(marker);
        if(automaticTools.IsChecked!=true&&automaticBatch&&installing!=null)installing.Cancel();
        if(automaticTools.IsChecked==true)awaitAuto();
        else notice.Text="Автообновление приложений выключено.";
      }catch{automaticTools.IsChecked=ToolsAutoEnabled(root);notice.Text="Не удалось сохранить настройку.";}
    };
    automatic.Content="Автообновление Hub";automatic.IsChecked=HubUpdate.Enabled(root);
    automatic.VerticalAlignment=VerticalAlignment.Center;automatic.Margin=new Thickness(10,4,0,4);
    automatic.SetResourceReference(Control.ForegroundProperty,"HubText");ops.Children.Add(automatic);
    update.Children.Add(ops);
    var preferences=new StackPanel();
    preferences.Children.Add(Text("Настройки",18,"HubText",true));
    var optionRow=new WrapPanel{Margin=new Thickness(0,7,0,12)};
    var themeLabel=Text("Тема оформления",13,"HubText",true);
    themeLabel.VerticalAlignment=VerticalAlignment.Center;themeLabel.Margin=new Thickness(0,2,10,2);
    optionRow.Children.Add(themeLabel);
    themePicker.Style=(Style)FindResource("HubSelect");themePicker.Width=143;themePicker.MinHeight=32;
    themePicker.ItemsSource=new[]{"Тёмная","Светлая"};themePicker.SelectedIndex=lightTheme?1:0;
    System.Windows.Automation.AutomationProperties.SetName(themePicker,"Тема оформления");
    System.Windows.Automation.AutomationProperties.SetAutomationId(themePicker,"HubTheme");
    themePicker.SelectionChanged+=(s,e)=>ApplyThemeChoice();
    optionRow.Children.Add(themePicker);preferences.Children.Add(optionRow);
    preferences.Children.Add(update);preferences.Children.Add(refresh);
    refresh.HorizontalAlignment=HorizontalAlignment.Left;
    settings=Frame(preferences,new Thickness(12));settings.Visibility=Visibility.Collapsed;
    preview=Frame(previewContent,new Thickness(14,12,14,12));
    preview.Visibility=Visibility.Collapsed;
    body.Children.Add(settings);body.Children.Add(recovery);body.Children.Add(preview);
    var catalogFrame=Frame(list,new Thickness(0));
    catalogFrame.Margin=new Thickness(0);body.Children.Add(catalogFrame);
    body.Children.Add(viewGuide);body.Children.Add(externalList);
    automatic.Click+=(s,e)=>{
      try{
        HubUpdate.SetEnabled(root,automatic.IsChecked==true);
        if(automatic.IsChecked!=true&&automaticTools.IsChecked!=true&&running!=null)running.Cancel();
        notice.Text=automatic.IsChecked==true?"Автообновление Hub включено.":"Автообновление Hub выключено.";
      }catch{automatic.IsChecked=HubUpdate.Enabled(root);notice.Text="Не удалось сохранить настройку.";}
    };
    search.TextChanged+=(s,e)=>Render();
    filter.SelectionChanged+=(s,e)=>Render();
    PreviewKeyDown+=(s,e)=>{
      if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();e.Handled=true;}
      else if(e.Key==Key.Escape&&search.IsKeyboardFocusWithin&&search.Text.Length>0){search.Clear();e.Handled=true;}
      else if(e.Key==Key.Escape&&preview.Visibility==Visibility.Visible){ClosePreview();e.Handled=true;}
    };
    LoadCatalog();Render();
    SizeChanged+=(s,e)=>{bool wide=e.NewSize.Width>=560;if(wide!=wideCards){wideCards=wide;Render();}};
    timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromSeconds(15)};
    timer.Tick+=async(s,e)=>{
      timer.Stop();if(!closing&&(automatic.IsChecked==true||automaticTools.IsChecked==true))await CheckUpdates(false);
      if(!closing){timer.Interval=TimeSpan.FromHours(4);timer.Start();}
    };
    if(!test)Loaded+=(s,e)=>timer.Start();
    Closed+=(s,e)=>{closing=true;timer.Stop();ClosePreview();if(running!=null)running.Cancel();if(installing!=null)installing.Cancel();};
  }
  void ToggleSettings(){
    if(settings.Visibility==Visibility.Visible){settings.Visibility=Visibility.Collapsed;return;}
    settings.Visibility=Visibility.Visible;settings.BringIntoView();
  }
  static System.Windows.Shapes.Path LineIcon(string geometry,string tone){
    var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(geometry),StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,StrokeEndLineCap=PenLineCap.Round,StrokeStartLineCap=PenLineCap.Round,Width=13,Height=13,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,tone);
    return icon;
  }
  static void StyleText(TextBlock t,double size,string tone,bool bold){
    t.FontSize=size;t.FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal;t.TextWrapping=TextWrapping.Wrap;
    t.SetResourceReference(TextBlock.ForegroundProperty,tone);
  }
  static TextBlock Text(string text,double size,string tone,bool bold){
    var t=new TextBlock{Text=text,Margin=new Thickness(0,2,0,2)};StyleText(t,size,tone,bold);return t;
  }
  Button Btn(string label,Action callback,bool primary=false){
    var b=new Button{Content=label,MinHeight=34,Padding=new Thickness(10,5,10,5),Margin=new Thickness(6,2,0,2),FontSize=12,FontWeight=FontWeights.SemiBold};
    b.Style=(Style)FindResource(primary?"HubPrimary":"HubButton");b.Click+=(s,e)=>callback();return b;
  }
  static Border Frame(UIElement child,Thickness padding){
    var f=new Border{Child=child,Padding=padding,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),Margin=new Thickness(0,0,0,8)};
    f.SetResourceReference(Border.BackgroundProperty,"HubCard");f.SetResourceReference(Border.BorderBrushProperty,"HubBorder");return f;
  }


  bool automaticBatch;
  static bool ToolsAutoEnabled(string root){
    try{var p=Path.Combine(root,"tools-auto-enabled");return File.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)==0;}catch{return false;}
  }
  async void awaitAuto(){await CheckUpdates(false);}
  static ToolEntry[] UpdateQueue(IEnumerable<ToolEntry> entries,string only){
    return entries.Where(x=>x.Available&&PinnedUpdate(x)!=null&&(only==null||x.Name==only)).ToArray();
  }
  void ClosePreview(){
    var pending=readingNotes;readingNotes=null;
    if(pending!=null)pending.Cancel();
    preview.Visibility=Visibility.Collapsed;previewContent.Children.Clear();
  }
  Button RenderPreview(ToolEntry[] batch,IDictionary<string,TextBlock> descriptions,Action confirm){
    previewContent.Children.Clear();
    previewContent.Children.Add(Text("Что изменилось",19,"HubText",true));
    previewContent.Children.Add(Text("Официальные заметки к проверенным версиям. Обновление ещё не скачивается.",13,"HubDim",false));
    var notesList=new StackPanel();
    foreach(var entry in batch){
      var title=Text(entry.Name+"  "+Catalog.Pretty(entry.Version)+" → "+Catalog.Pretty(PinnedUpdate(entry)),14,"HubText",true);
      title.Margin=new Thickness(0,8,0,2);notesList.Children.Add(title);
      var text=Text("Загружаю описание релиза с GitHub…",13,"HubDim",false);
      descriptions.Add(entry.Name,text);notesList.Children.Add(text);
    }
    previewContent.Children.Add(new ScrollViewer{Content=notesList,MaxHeight=235,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
    var buttons=new WrapPanel{Margin=new Thickness(0,8,0,0)};
    var agree=Btn(batch.Length>1?"Установить обновления":"Установить обновление",confirm,true);
    agree.IsEnabled=false;
    System.Windows.Automation.AutomationProperties.SetAutomationId(agree,"HubUpdatePreviewConfirm");
    buttons.Children.Add(agree);buttons.Children.Add(Btn("Отмена",ClosePreview));
    previewContent.Children.Add(buttons);preview.Visibility=Visibility.Visible;return agree;
  }
  void ScrollToUpdatePreview(){
    Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
      if(!closing&&preview.Visibility==Visibility.Visible)preview.BringIntoView();
    }));
  }
  static string NotesDisplay(string value){
    return String.IsNullOrEmpty(value)?"Заметок для этой версии нет или GitHub недоступен. Можно продолжить с проверенным пакетом.":value;
  }
  async Task ShowUpdatePreview(string only){
    if(closing||installing!=null)return;
    LoadCatalog();
    var batch=UpdateQueue(tools,only);
    ClosePreview();
    if(batch.Length==0){notice.Text="Нет проверенных обновлений для приложений из Hub.";Render();return;}
    var selected=new HashSet<string>(batch.Select(x=>x.Name),StringComparer.Ordinal);
    var descriptions=new Dictionary<string,TextBlock>(StringComparer.Ordinal);
    var agree=RenderPreview(batch,descriptions,async()=>{
      if(closing||installing!=null)return;
      ClosePreview();await UpdateTools(only,false,selected);
    });
    var token=new CancellationTokenSource();readingNotes=token;
    ScrollToUpdatePreview();
    try{
      var notes=await Task.WhenAll(batch.Select(entry=>Task.Run(()=>{
        try{return Catalog.ReleaseNotes(entry.Repo,PinnedUpdate(entry),token.Token);}catch{return null;}
      },token.Token)));
      if(closing||readingNotes!=token||token.IsCancellationRequested)return;
      for(int i=0;i<batch.Length;i++)descriptions[batch[i].Name].Text=NotesDisplay(notes[i]);
    }catch(OperationCanceledException){}
    finally{
      if(readingNotes==token){readingNotes=null;agree.IsEnabled=true;}
      token.Dispose();
    }
  }
  async Task UpdateTools(string only,bool auto,ISet<string> reviewed=null){
    if(closing||installing!=null)return;
    LoadCatalog();
    if(auto&&preview.Visibility==Visibility.Visible)return;
    var batch=UpdateQueue(tools,only).Where(x=>auto?!File.Exists(Path.Combine(toolRoot,"tools",x.Name,"active-rollback")):
      reviewed!=null&&reviewed.Contains(x.Name)).ToArray();
    if(batch.Length==0){if(!auto)notice.Text="Нет проверенных обновлений для приложений, установленных через Hub. Внешние установки обновляются отдельно.";Render();return;}
    var token=new CancellationTokenSource();installing=token;automaticBatch=auto;
    var done=new List<string>();var fail=new List<string>();bool viewChanged=false;
    try{
      foreach(var entry in batch){
        if(closing||token.IsCancellationRequested)break;
        downloading=entry.Name;downloadStatus="Готовлю проверенное обновление…";Render();
        notice.Text=entry.Name+" · "+(done.Count+fail.Count+1)+" из "+batch.Length;
        var progress=new Progress<string>(message=>{
          if(closing||token.IsCancellationRequested||installing!=token||downloading!=entry.Name)return;
          downloadStatus=message;if(downloadText!=null)downloadText.Text=message;
        });
        try{
          var updated=await Task.Run(()=>ToolInstaller.Install(toolRoot,entry.Name,token.Token,progress),token.Token);
          if(!entry.Extension)try{ManagedTools.Shortcut(toolRoot,desk,entry.Name,updated,false,true);}catch{}
          done.Add(entry.Name+" "+ToolInstaller.KnownVersion(entry.Name));
          if(entry.Extension)viewChanged=true;
        }catch(Exception e){
          if(token.IsCancellationRequested)break;
          var active=ToolInstaller.Installed(toolRoot,entry.Name);
          bool unchanged=String.Equals(active,entry.Target,StringComparison.OrdinalIgnoreCase);
          if(!unchanged&&ToolInstaller.HasPrevious(toolRoot,entry.Name))recoveryApp=entry.Name;
          fail.Add(entry.Name+": "+e.Message+(unchanged?" Текущая версия не переключалась.":String.Empty));
        }
      }
    }finally{
      installing=null;downloading=null;downloadText=null;automaticBatch=false;
      bool cancelled=token.IsCancellationRequested;token.Dispose();
      if(!closing){
        LoadCatalog();Render();
        var summary=new List<string>();
        if(done.Count>0)summary.Add("Подготовлено: "+String.Join(", ",done)+". Приложения не перезапускались; открывай новые версии из Hub.");
        if(viewChanged)summary.Add("View: подключи новую папку в браузере по инструкции.");
        if(fail.Count>0)summary.Add("Не обновилось: "+String.Join("; ",fail)+".");
        if(cancelled)summary.Add("Оставшиеся загрузки отменены.");
        notice.Text=String.Join(" ",summary);
      }
    }
  }
  async Task InstallTool(ToolEntry entry) {
    if(closing||installing!=null)return;
    ClosePreview();
    var c=new CancellationTokenSource();installing=c;downloading=entry.Name;downloadStatus="Скачиваю…";
    notice.Text="Скачиваю "+entry.Name+" "+ToolInstaller.KnownVersion(entry.Name)+" и проверяю пакет…";Render();
    try{
      var progress=new Progress<string>(message=>{
        if(closing||c.IsCancellationRequested||installing!=c)return;
        downloadStatus=message;
        if(downloadText!=null)downloadText.Text=message;
      });
      Directory.CreateDirectory(toolRoot);
      string installed=await Task.Run(()=>ToolInstaller.Install(toolRoot,entry.Name,c.Token,progress),c.Token);
      bool shortcut=false;
      if(!entry.Extension)try{shortcut=ManagedTools.Shortcut(toolRoot,desk,entry.Name,installed,false,false);}catch{}
      if(!closing&&!c.IsCancellationRequested){
        LoadCatalog();
        notice.Text=entry.Extension?"View скачан. Осталось подключить его в браузере.":entry.Name+" установлен. "+(shortcut?"Ярлык на рабочем столе.":"Ярлык не изменён; открой приложение из Hub.");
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
      Title=entry.Extension?"Выбери manifest.json в папке View":entry.Name=="Mix"?"Выбери Mix.Launcher.exe или Mix.exe":"Выбери "+entry.Name+".exe",
      Filter=entry.Extension?"Манифест View|manifest.json":entry.Name=="Mix"?"Mix|Mix.Launcher.exe;Mix.exe":entry.Name+"|"+entry.Name+".exe",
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
  void LoadCatalog(){tools=ReadCatalog(root,docs,desk,local,toolRoot);}
  static ToolEntry[] ReadCatalog(string root,string docs,string desk,string local,string managedRoot=null){
    var result=Catalog.Read(docs,desk,local);
    foreach(var tool in result){
      if(tool.Available&&tool.Extension)continue;
      string tag;
      var installed=ToolInstaller.Installed(managedRoot??root,tool.Name,out tag);
      var managedVersion=tool.Name=="Mix"&&installed!=null?Catalog.InstalledVersion("Mix",installed):Catalog.Parse(tag);
      if(installed!=null&&PreferManaged(tool.Version,managedVersion)&&Catalog.UseSelected(tool,installed)){
        tool.Managed=true;tool.Version=managedVersion??tool.Version;
        var version=Catalog.Pretty(tool.Version);
        tool.VersionLabel=(tool.Extension?"Файлы расширения":"Установлено в Hub")+(version==null?"":" · "+version);
      }
    }
    Catalog.ReadSelections(result,root);
    return result;
  }
  static bool PreferManaged(Version discovered,Version managed){
    return managed!=null&&(discovered==null||managed>=discovered);
  }
  void RemoveTool(ToolEntry entry){
    if(installing!=null)return;
    LoadCatalog();
    entry=tools.FirstOrDefault(x=>x.Name==entry.Name&&x.Managed);
    if(entry==null)return;
    var name=entry.Name;
    if(entry.Extension){
      notice.Text="Сначала удали View в brave://extensions или на странице расширений своего браузера. Затем можно убрать файлы из Hub.";
    }
    if(MessageBox.Show(this,entry.Extension?
       "Уже удалил View из браузера? Hub уберёт свои файлы расширения в корзину.":
       "Убрать "+name+" из Hub? Настройки и личные файлы сохранятся. Пакеты будут помещены в корзину.",
       "Удаление "+name,MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
    if(!entry.Extension&&ManagedTools.IsRunning(name)){notice.Text="Закрой "+name+" и повтори удаление.";return;}
    try{
      var backup=ToolInstaller.Remove(toolRoot,name);
      if(!entry.Extension)try{ManagedTools.Shortcut(toolRoot,desk,name,null,true,true);}catch{}
      notice.Text=ManagedTools.RecycleRemoval(toolRoot,name,backup)?name+" удалён из Hub. Файлы в корзине.":name+" убран из Hub. Корзина недоступна, резервная копия: "+backup;
    }catch(Exception e){notice.Text="Не удалось удалить "+name+": "+e.Message;}
    LoadCatalog();Render();
  }
  void RollbackTool(ToolEntry entry){
    if(installing!=null||entry==null||!entry.Managed)return;
    LoadCatalog();
    entry=tools.FirstOrDefault(x=>x.Name==entry.Name&&x.Managed);
    if(entry==null||ToolInstaller.PreviousTag(toolRoot,entry.Name)==null){recoveryApp=null;Render();return;}
    try{
      ToolInstaller.Rollback(toolRoot,entry.Name);
      var previous=ToolInstaller.Installed(toolRoot,entry.Name);
      if(!entry.Extension)try{ManagedTools.Shortcut(toolRoot,desk,entry.Name,previous,false,true);}catch{}
      string tag;ToolInstaller.Installed(toolRoot,entry.Name,out tag);
      recoveryApp=null;
      notice.Text=entry.Name+" "+Catalog.Pretty(Catalog.Parse(tag))+" выбрана. "+(entry.Extension?
        "Переподключи папку в браузере.":"Если приложение открыто, закрой его сам и запусти из Hub.");
    }catch(Exception e){notice.Text=e.Message;}
    LoadCatalog();Render();
  }
  static Version PinnedUpdate(ToolEntry tool){
    var pin=tool.Managed&&tool.Available?Catalog.Parse(ToolInstaller.KnownVersion(tool.Name)):null;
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
    var icon=LineIcon("M14,8 A5,5 0 1 0 15,13 M14,4 V8 H10","HubText");
    icon.Margin=new Thickness(0,0,5,0);
    var checkLabel=wideCards?"Проверить все":"Проверить";
    var checkBody=new StackPanel{Orientation=Orientation.Horizontal};
    checkBody.Children.Add(icon);checkBody.Children.Add(Text(checkLabel,12,"HubText",true));check.Content=checkBody;
    check.ToolTip="Сравнить версии Hub и всех приложений каталога с GitHub.";
    System.Windows.Automation.AutomationProperties.SetName(check,"Проверить обновления всех приложений");
    body.Margin=wideCards?new Thickness(23,16,23,20):new Thickness(13,12,13,16);
    responsiveSearch.Width=wideCards?180:Double.NaN;
    responsiveSearch.HorizontalAlignment=wideCards?HorizontalAlignment.Right:HorizontalAlignment.Stretch;
    DockPanel.SetDock(responsiveFilters,wideCards?Dock.Left:Dock.Top);
    list.Children.Clear();downloadText=null;RenderRecovery();
    var q=Catalog.Terms(search.Text);
    var mode=(CatalogFilter)Math.Max(0,filter.SelectedIndex);
    var entries=tools??new ToolEntry[0];
    var updateCount=UpdateQueue(entries,null).Length;
    updateAll.IsEnabled=installing==null&&updateCount>0;
    updateAll.Visibility=updateCount>1?Visibility.Visible:Visibility.Collapsed;
    for(int i=0;i<filters.Length;i++){
      if(i==(int)mode)filters[i].SetResourceReference(Button.BackgroundProperty,"HubSelected");
      else filters[i].SetResourceReference(Button.BackgroundProperty,"HubButtonBg");
    }
    var visualOrder=new[]{"Slot","Sync","Link","Blink","Mix","View","Space","Preset"};
    foreach(var tool in entries.OrderBy(t=>Array.IndexOf(visualOrder,t.Name))){
      Version latest;bool hasStatus=checkedVersions.TryGetValue(tool.Name,out latest);
      Version pin=PinnedUpdate(tool);
      bool newer=Catalog.AvailableUpdate(tool,latest)||pin!=null;
      bool visible=mode==CatalogFilter.All||mode==CatalogFilter.Local&&tool.Available||
        mode==CatalogFilter.Download&&!tool.Available&&ToolInstaller.KnownVersion(tool.Name)!=null||
        mode==CatalogFilter.Updates&&newer;
      if(downloading!=tool.Name&&(!visible||!Catalog.Matches(tool,q)))continue;
      var row=new Grid{MinHeight=48,Margin=new Thickness(10,1,9,1)};
      row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
      row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
      row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
      var appIcon=new Image{Source=CardIcons[tool.Name],Width=24,Height=24,Stretch=Stretch.Uniform,SnapsToDevicePixels=true,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
      RenderOptions.SetBitmapScalingMode(appIcon,BitmapScalingMode.HighQuality);
      var tile=new Border{Width=32,Height=32,CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),Child=appIcon,Margin=new Thickness(0,0,9,0),VerticalAlignment=VerticalAlignment.Center};
      tile.SetResourceReference(Border.BackgroundProperty,"HubButtonBg");tile.SetResourceReference(Border.BorderBrushProperty,"HubBorder");
      row.Children.Add(tile);
      var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
      bool active=downloading==tool.Name;
      var main=Btn(active?"Отменить":pin!=null?"Обновить":!tool.Available?"Скачать":tool.Extension?"Настроить":"Открыть",async()=>{
        if(active){if(installing!=null)installing.Cancel();}
        else if(pin!=null)await ShowUpdatePreview(tool.Name);
        else if(tool.Available)Launch(tool);
        else await InstallTool(tool);
      },pin!=null&&!active);
      main.MinHeight=29;main.MinWidth=wideCards?83:69;main.Padding=new Thickness(7,3,7,3);
      if(!active&&(!tool.Available||pin!=null))main.IsEnabled=installing==null;
      if(pin!=null)main.ToolTip="Что изменилось в "+Catalog.Pretty(pin)+" перед установкой";
      else if(tool.Extension&&tool.Available)main.ToolTip="Показать шаги установки View для Brave, Chrome или Edge";
      else if(!tool.Available)main.ToolTip="Скачать проверенную версию "+ToolInstaller.KnownVersion(tool.Name);
      var adjust=new ContextMenu();
      adjust.SetResourceReference(Control.BackgroundProperty,"HubCard");
      adjust.SetResourceReference(Control.ForegroundProperty,"HubText");
      adjust.SetResourceReference(Control.BorderBrushProperty,"HubBorder");
      var select=new MenuItem{Header=tool.Extension?"Выбрать папку View":"Выбрать файл…" };
      select.Click+=(a,b)=>SelectLocal(tool);adjust.Items.Add(select);
      var reset=new MenuItem{Header="Сбросить выбранный путь"};
      reset.Click+=(a,b)=>ForgetLocal(tool);adjust.Items.Add(reset);
      if(tool.Available&&pin!=null){
        var open=new MenuItem{Header=tool.Extension?"Настроить":"Открыть"};open.Click+=(a,b)=>Launch(tool);adjust.Items.Add(open);
      }
      if(tool.Managed){
        var previous=ToolInstaller.PreviousTag(toolRoot,tool.Name);
        if(previous!=null){
          var rollback=new MenuItem{Header="Откатить до "+Catalog.Pretty(Catalog.Parse(previous)),IsEnabled=installing==null};
          rollback.Click+=(a,b)=>RollbackTool(tool);adjust.Items.Add(rollback);
        }
        var remove=new MenuItem{Header="Удалить из Hub…"};
        remove.Click+=(a,b)=>RemoveTool(tool);adjust.Items.Add(remove);
      }
      if(tool.ReleasePage!=null){
        var releases=new MenuItem{Header=newer&&pin==null?"Что нового на GitHub":"Релизы на GitHub"};
        releases.Click+=(a,b)=>OpenUrl(tool.ReleasePage);adjust.Items.Add(releases);
      }
      var badge=pin!=null?"Есть обновление":newer?"Есть новая версия":tool.Available?"Установлено":null;
      var tooltip=(tool.VersionLabel??String.Empty).Trim();
      if(pin!=null)tooltip+=" · Проверенная версия "+Catalog.Pretty(pin);
      if(hasStatus)tooltip+=" · "+Catalog.ReleaseStatus(tool,latest);
      if(!active&&!String.IsNullOrEmpty(badge)&&wideCards){
        var badgeText=Text(badge,10,"HubDim",true);badgeText.Margin=new Thickness(0);badgeText.TextWrapping=TextWrapping.NoWrap;
        var chip=Frame(badgeText,new Thickness(6,2,6,2));chip.Margin=new Thickness(0,0,2,0);
        chip.ToolTip=tooltip;chip.VerticalAlignment=VerticalAlignment.Center;
        if(newer)chip.SetResourceReference(Border.BackgroundProperty,"HubSelected");
        actions.Children.Add(chip);
      }
      actions.Children.Add(main);row.ContextMenu=adjust;main.ContextMenu=adjust;
      if(tool.Managed){
        var more=Btn("⋯",()=>{adjust.PlacementTarget=main;adjust.IsOpen=true;});
        more.MinHeight=29;more.Width=23;more.Padding=new Thickness(1);more.Margin=new Thickness(3,2,0,2);
        more.BorderBrush=Brushes.Transparent;more.Background=Brushes.Transparent;more.ToolTip="Действия с "+tool.Name;
        System.Windows.Automation.AutomationProperties.SetName(more,"Действия с "+tool.Name);
        actions.Children.Add(more);
      }
      Grid.SetColumn(actions,2);row.Children.Add(actions);
      var info=new StackPanel{Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,ToolTip=tooltip};
      var appName=Text(tool.Name,13,"HubText",true);appName.Margin=new Thickness(0);info.Children.Add(appName);
      var detail=Text(active?downloadStatus:tool.Subtitle,11,"HubDim",false);
      detail.TextWrapping=TextWrapping.NoWrap;detail.TextTrimming=TextTrimming.CharacterEllipsis;
      detail.Margin=new Thickness(0,1,0,0);
      if(active)downloadText=detail;
      info.Children.Add(detail);
      Grid.SetColumn(info,1);row.Children.Add(info);
      var card=new Border{Child=row,Tag=tool.Name,BorderThickness=new Thickness(0,list.Children.Count==0?0:1,0,0)};
      card.SetResourceReference(Border.BorderBrushProperty,"HubBorder");list.Children.Add(card);
    }
    int visibleCount=list.Children.Count;
    RenderExternal(mode,q);
    if(visibleCount==0&&externalList.Visibility!=Visibility.Visible)list.Children.Add(Text(EmptyMessage(mode,q),14,"HubDim",false));
  }

  void RenderExternal(CatalogFilter mode,string[] query){
    externalList.Children.Clear();
    var cards=mode==CatalogFilter.All?Catalog.External().Where(x=>Catalog.Matches(x,query)).ToArray():new ExternalProject[0];
    externalList.Visibility=cards.Length==0?Visibility.Collapsed:Visibility.Visible;
    if(cards.Length==0)return;
    externalList.Children.Add(Text("Сторонние проекты",17,"HubText",true));
    var note=Text("Внешние ссылки. Hub не скачивает, не запускает и не обновляет эти программы.",12,"HubDim",false);
    note.Margin=new Thickness(0,3,0,8);externalList.Children.Add(note);
    foreach(var project in cards){
      var stack=new StackPanel();
      stack.Children.Add(Text(project.Name,14,"HubText",true));
      stack.Children.Add(Text(project.Subtitle,12,"HubDim",false));
      var button=Btn("Открыть GitHub",()=>OpenUrl(project.Url));
      button.HorizontalAlignment=HorizontalAlignment.Left;
      button.ToolTip=project.Url;
      System.Windows.Automation.AutomationProperties.SetName(button,"Открыть "+project.Name+" на GitHub");
      stack.Children.Add(button);
      var frame=Frame(stack,new Thickness(13,9,12,9));frame.Tag=project.Url;
      externalList.Children.Add(frame);
    }
  }

  readonly Border viewGuide;
  readonly TextBox viewPath=new TextBox();
  readonly TextBlock viewHint=new TextBlock();
  Border MakeViewGuide(){
    var p=new StackPanel();
    p.Children.Add(Text("Настроить View",17,"HubText",true));
    p.Children.Add(Text("1. Открой brave://extensions, chrome://extensions или edge://extensions.",13,"HubDim",false));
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
    actions.Children.Add(Btn("Нативный режим Windows",()=>OpenUrl("https://github.com/uvi0n/View/releases/tag/v"+ToolInstaller.KnownVersion("View"))));
    actions.Children.Add(Btn("Готово",()=>viewGuide.Visibility=Visibility.Collapsed));
    p.Children.Add(Text("Hub ставит только файлы расширения. Для Windows-компаньона скачай отдельный архив View-Desktop-Windows.zip из релиза и следуй его инструкции.",12,"HubDim",false));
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
      var process=Process.Start(start);
      if(process==null){ShowLaunchFailure(safe);return;}
      if(safe.Managed&&ToolInstaller.HasPrevious(toolRoot,safe.Name)&&launching.Add(safe.Name))WatchLaunch(process,safe);
      else process.Dispose();
    }catch{ShowLaunchFailure(safe);}
  }
  async void WatchLaunch(Process process,ToolEntry entry){
    try{
      bool failed=await Task.Run(()=>{using(process)return process.WaitForExit(3500)&&process.ExitCode!=0;});
      if(!closing&&failed)ShowLaunchFailure(entry);
    }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
    finally{launching.Remove(entry.Name);}
  }
  void ShowLaunchFailure(ToolEntry failed){
    LoadCatalog();
    var current=tools.FirstOrDefault(x=>x.Name==failed.Name);
    if(current!=null&&!String.Equals(current.Target,failed.Target,StringComparison.OrdinalIgnoreCase))return;
    recoveryApp=current!=null&&current.Managed?current.Name:null;
    notice.Text="Не удалось открыть "+failed.Name+(failed.Version==null?"":" "+Catalog.Pretty(failed.Version))+".";
    Render();
  }
  void RenderRecovery(){
    recovery.Children.Clear();
    if(String.IsNullOrEmpty(recoveryApp)||tools==null)return;
    var current=tools.FirstOrDefault(x=>x.Name==recoveryApp&&x.Managed);
    if(current==null)return;
    var previous=ToolInstaller.PreviousTag(toolRoot,current.Name);
    if(previous==null)return;
    var button=Btn("Откатить "+current.Name+" до "+Catalog.Pretty(Catalog.Parse(previous)),()=>RollbackTool(current),true);
    button.IsEnabled=installing==null;
    System.Windows.Automation.AutomationProperties.SetAutomationId(button,"HubRecoveryRollback");
    recovery.Children.Add(button);
  }
  static string CatalogCheckSummary(ToolEntry[] entries,Version[] versions,string hubStatus){
    int done=0,updates=0;var unavailable=new List<string>();
    for(int i=0;i<entries.Length;i++){
      var v=versions[i];
      if(v==null)unavailable.Add(entries[i].Name);
      else{done++;if(Catalog.AvailableUpdate(entries[i],v))updates++;}
    }
    string apps="Приложения: "+done+"/"+entries.Length+" · Обновлений: "+updates;
    if(unavailable.Count>0)apps+=" · Не проверено: "+String.Join(", ",unavailable);
    return String.IsNullOrEmpty(hubStatus)?apps:apps+" · "+hubStatus;
  }
  async Task CheckUpdates(bool manual){
    if(closing||running!=null)return;
    var ct=new CancellationTokenSource();running=ct;check.IsEnabled=false;
    string hubCheck=null;
    try{
      if(manual){notice.Text="Проверяю Hub и все приложения…";LoadCatalog();Render();}
      var status=manual||automatic.IsChecked==true?await Task.Run(()=>HubUpdate.Check(root,ct.Token,manual),ct.Token):String.Empty;
      if(closing||ct.IsCancellationRequested)return;
      if(manual)hubCheck=status;
      else if(status.IndexOf("загружен",StringComparison.Ordinal)>=0)notice.Text=status;
    }catch(Exception){if(manual&&!closing&&!ct.IsCancellationRequested)hubCheck="Не удалось проверить обновление Hub.";}
    try{
      if((manual||automaticTools.IsChecked==true)&&!closing&&!ct.IsCancellationRequested){
        var repoTools=tools.Where(t=>t.Repo!=null).ToArray();
        var versions=await Task.WhenAll(repoTools.Select(t=>Task.Run(()=>{try{return Catalog.Latest(t.Repo,ct.Token);}catch{return null;}},ct.Token)));
        if(!closing&&!ct.IsCancellationRequested){
          for(int i=0;i<repoTools.Length;i++){
            var item=repoTools[i];var version=versions[i];
            checkedVersions[item.Name]=version;
          }
          if(manual)notice.Text=CatalogCheckSummary(repoTools,versions,hubCheck);
          Render();
        }
      }
    }catch(OperationCanceledException){}
    finally{running=null;ct.Dispose();if(!closing)check.IsEnabled=true;}
    if(!manual&&!closing&&automaticTools.IsChecked==true)await UpdateTools(null,true);
  }
  string[] VisibleCards(){return list.Children.OfType<Border>().Select(x=>x.Tag as string).ToArray();}
  void AssertCards(params string[] names){
    if(!VisibleCards().SequenceEqual(names))
      throw new Exception("Filter selection "+filter.SelectedIndex+": got "+String.Join(",",VisibleCards()));
  }
  void VerifyFilters(string dir){
    if(filters.Length!=2||filters.Any(b=>Equals(b.Content,"↓")||Equals(b.Content,"↑")))
      throw new Exception("Only All and Installed filters are visible");
    var only=new ToolEntry("Fixture","","","","Fixture"){Target="fixture.exe",Version=new Version(1,0,0,0)};
    var erased=new ToolEntry("Offline","","","","Offline");
    var stat=CatalogCheckSummary(new[]{only,erased},new[]{new Version(1,0,1,0),(Version)null},"Hub status");
    if(!stat.Contains("1/2")||!stat.Contains("Обновлений: 1")||!stat.Contains("Не проверено: Offline")||!stat.Contains("Hub status"))
      throw new Exception("All-app check summary must show failures and update count separately");
    var saved=tools;
    var fixture=Path.Combine(dir,"filter-fixture-"+Guid.NewGuid().ToString("N"));
    if(!PreferManaged(new Version(0,1,5,0),new Version(0,1,6,0))||!PreferManaged(new Version(0,1,6,0),new Version(0,1,6,0))||PreferManaged(new Version(0,1,7,0),new Version(0,1,6,0)))throw new Exception("Managed version priority");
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
      if(!view.Managed||view.Version!=new Version(0,1,2,0)||PinnedUpdate(view)!=Catalog.Parse(ToolInstaller.KnownVersion("View"))||
         !blink.Managed||blink.Version!=new Version(9,1,1,0)||PinnedUpdate(blink)!=Catalog.Parse(ToolInstaller.KnownVersion("Blink")))
        throw new Exception("Read old managed package and version");
      checkedVersions["Slot"]=new Version(1,3,36,0);
      Render();AssertCards("Slot","Sync","Link","Blink","Mix","View","Space","Preset");
      filter.SelectedIndex=(int)CatalogFilter.Local;AssertCards("Blink","View");
      filter.SelectedIndex=(int)CatalogFilter.Download;AssertCards("Slot","Sync","Link","Mix","Space","Preset");
      search.Text="браузера";AssertCards();
      downloading="View";downloadStatus="Проверяю пакет…";Render();AssertCards("View");
      if(downloadText==null||downloadText.Text!=downloadStatus)throw new Exception("Download must remain easy to cancel");
      downloading=null;search.Clear();AssertCards("Slot","Sync","Link","Mix","Space","Preset");
      filter.SelectedIndex=(int)CatalogFilter.Updates;AssertCards("Blink","View");
      search.Text="браузера";AssertCards("View");
      search.Clear();
      var currentView=ToolInstaller.KnownVersion("View"); var newest=Path.Combine(profile,"tools","View","v"+currentView,@"extension\manifest.json");
      Directory.CreateDirectory(Path.GetDirectoryName(newest));
      File.WriteAllText(newest,"{\"name\":\"View\",\"version\":\""+currentView+"\",\"manifest_version\":3}");
      tools=ReadCatalog(profile,missing,missing,missing);
      if(!File.Exists(oldView)||tools.Single(x=>x.Name=="View").Version!=Catalog.Parse(currentView))
        throw new Exception("Verified update did not preserve previous package");
      Render();AssertCards("Blink");
      var external=Path.Combine(fixture,@"user-chosen\extension\manifest.json");
      Directory.CreateDirectory(Path.GetDirectoryName(external));
      File.Copy(oldView,external);
      File.WriteAllText(Path.Combine(profile,"View.path"),external);
      tools=ReadCatalog(profile,missing,missing,missing);
      if(tools.Single(x=>x.Name=="View").Managed)throw new Exception("User-selected path marked Hub-managed");
      Render();AssertCards("Blink");
      checkedVersions["View"]=new Version(0,1,3,0);Render();AssertCards("Blink","View");
      filters[(int)CatalogFilter.All].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      if(filter.SelectedIndex!=(int)CatalogFilter.All)throw new Exception("Filter button did not select All");
      foreach(var width in new[]{320,790}){
        wideCards=width>=560;Render();
        body.Measure(new Size(width,1200));body.Arrange(new Rect(0,0,width,body.DesiredSize.Height));
        if(filters.Any(b=>b.ActualWidth<20||b.ActualWidth>width)||search.ActualWidth<90)throw new Exception("Responsive filter");
      }
    }finally{
      downloading=null;checkedVersions.Clear();tools=saved;search.Clear();
      filter.SelectedIndex=(int)CatalogFilter.All;Render();
    }
  }

  static void VerifyManaged(string dir){
    var fixture=Path.Combine(dir,"managed-fixture-"+Guid.NewGuid().ToString("N"));
    var desk=Path.Combine(fixture,"desktop");var home=Path.Combine(fixture,"profile");
    var old=Path.Combine(home,@"tools\Sync\v0.1.4\Sync.exe");
    var latest=Path.Combine(home,"tools","Sync","v"+ToolInstaller.KnownVersion("Sync"),"Sync.exe");
    Directory.CreateDirectory(desk);Directory.CreateDirectory(Path.GetDirectoryName(old));Directory.CreateDirectory(Path.GetDirectoryName(latest));
    File.Copy(Assembly.GetExecutingAssembly().Location,old);
    File.Copy(old,latest);
    var link=Path.Combine(desk,"Sync.lnk");
    File.WriteAllText(link,"unrelated shortcut");
    bool preserved=false;
    try{preserved=!ManagedTools.Shortcut(home,desk,"Sync",latest,false,false);}catch{preserved=true;}
    if(!preserved||File.ReadAllText(link)!="unrelated shortcut")throw new Exception("Unowned shortcut overwritten");
    File.Delete(link);
    if(!ManagedTools.Shortcut(home,desk,"Sync",latest,false,false)||!File.Exists(link))
      throw new Exception("Managed shortcut creation");
    if(ToolInstaller.Installed(home,"Sync")!=latest)throw new Exception("Managed generation selection");
    ToolInstaller.Rollback(home,"Sync");
    if(ToolInstaller.Installed(home,"Sync")!=old)throw new Exception("Managed rollback");
    if(!ManagedTools.Shortcut(home,desk,"Sync",old,false,true))throw new Exception("Managed shortcut switched to previous version");
    if(ToolInstaller.Install(home,"Sync",CancellationToken.None)!=latest||ToolInstaller.Installed(home,"Sync")!=latest)
      throw new Exception("Managed cached activation");
    var backup=ToolInstaller.Remove(home,"Sync");
    if(!Directory.Exists(backup)||Directory.GetDirectories(backup).Length!=2||ToolInstaller.Installed(home,"Sync")!=null)
      throw new Exception("Managed uninstall must preserve recoverable copies");
    if(!ManagedTools.Shortcut(home,desk,"Sync",null,true,true)||File.Exists(link))
      throw new Exception("Managed shortcut removal");
    if(ToolsAutoEnabled(home))throw new Exception("Auto-update initially opt in");
  }
  static void SaveUpdatePreview(MainPanel panel,string directory,string name,int width){
    panel.wideCards=width>=560;
    panel.Render();
    var rootVisual=(FrameworkElement)panel.Content;
    rootVisual.Measure(new Size(width,840));rootVisual.Arrange(new Rect(0,0,width,840));
    rootVisual.UpdateLayout();
    var image=new RenderTargetBitmap(width,840,96,96,PixelFormats.Pbgra32);
    image.Render(rootVisual);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
    using(var file=File.Create(Path.Combine(directory,name)))png.Save(file);
  }
  static void VerifyUpdateUX(string directory){
    var expected=new Version(0,1,7,0);
    const string json="{\"tag_name\":\"v0.1.7\",\"draft\":false,\"prerelease\":false,\"body\":\"## Исправления\\n- Пункт https://example.invalid\\n<script>не запускать</script>\\u202e\"}";
    var text=Catalog.NotesFrom(json,expected);
    if(text==null||!text.StartsWith("Исправления\n• Пункт ",StringComparison.Ordinal)||text.IndexOf('\u202e')>=0||
       Catalog.NotesFrom(json, new Version(0,1,8,0))!=null||Catalog.NotesFrom(json.Replace("v0.1.7","vv0.1.7"),expected)!=null||
       Catalog.NotesFrom(json.Replace("\"draft\":false","\"draft\":true"),expected)!=null||
       Catalog.NotesFrom(json.Replace("\"prerelease\":false","\"prerelease\":true"),expected)!=null)
      throw new Exception("Plain notes, exact stable release only");
    if(!NotesDisplay(null).Contains("проверенным пакетом"))throw new Exception("Offline notes fallback");
    var profile=Path.Combine(directory,"update-ux-fixture-"+Guid.NewGuid().ToString("N"));
    var old=Path.Combine(profile,@"tools\Sync\v0.1.4\Sync.exe");
    var current=Path.Combine(profile,"tools","Sync","v"+ToolInstaller.KnownVersion("Sync"),"Sync.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(old));
    Directory.CreateDirectory(Path.GetDirectoryName(current));
    File.Copy(Assembly.GetExecutingAssembly().Location,old);
    bool interrupted=false;
    try{ToolInstaller.Install(profile,"Sync",CancellationToken.None);}catch(IOException){interrupted=true;}
    if(!interrupted||ToolInstaller.Installed(profile,"Sync")!=old||ToolInstaller.HasPrevious(profile,"Sync"))
      throw new Exception("Failed pre-switch install must keep active old version without bogus rollback");
    var fixture=new MainPanel(profile,true,true);
    try{
      var app=fixture.tools.Single(x=>x.Name=="Sync");
      int approved=0;var descriptions=new Dictionary<string,TextBlock>();
      var agree=fixture.RenderPreview(new[]{app},descriptions,()=>approved++);
      if(agree.IsEnabled||fixture.preview.Visibility!=Visibility.Visible||approved!=0)
        throw new Exception("Update cannot start before notes and approval");
      var note=descriptions["Sync"];note.Text=NotesDisplay(text);
      if(note.Text!=text||note.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any())throw new Exception("Notes must be plain, inert text");
      var wrapper=(WrapPanel)fixture.previewContent.Children[fixture.previewContent.Children.Count-1];
      ((Button)wrapper.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      if(fixture.preview.Visibility!=Visibility.Collapsed||approved!=0)throw new Exception("Cancel must not install");
      descriptions.Clear();agree=fixture.RenderPreview(new[]{app},descriptions,()=>approved++);
      descriptions["Sync"].Text="• Восстановили запуск приложения при отключённой камере.\n• Улучшили обработку ошибок Bluetooth.";
      agree.IsEnabled=true;
      SaveUpdatePreview(fixture,directory,"hub-update-review.png",320);
      SaveUpdatePreview(fixture,directory,"hub-update-review-wide.png",790);
      agree.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      if(approved!=1)throw new Exception("Manual confirmation not routed");
      fixture.ClosePreview();
      File.Copy(old,current);
      fixture.LoadCatalog();fixture.Render();
      if(ToolInstaller.PreviousTag(profile,"Sync")!="v0.1.4")throw new Exception("Safe predecessor missing");
      fixture.ShowLaunchFailure(fixture.tools.Single(x=>x.Name=="Sync"));
      var rollback=fixture.recovery.Children.OfType<Button>().SingleOrDefault();
      if(rollback==null||!Object.Equals(rollback.Content,"Откатить Sync до 0.1.4"))
        throw new Exception("Failure did not surface accessible rollback");
      SaveUpdatePreview(fixture,directory,"hub-update-recovery.png",790);
      rollback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      if(ToolInstaller.Installed(profile,"Sync")!=old||!File.Exists(current)||fixture.recovery.Children.Count!=0||
         ToolInstaller.PreviousTag(profile,"Sync")!=null)
        throw new Exception("Rollback must switch activation, preserve both binaries, and hide nonexistent older version");
      fixture.ShowLaunchFailure(fixture.tools.Single(x=>x.Name=="Sync"));
      if(fixture.recovery.Children.Count!=0)throw new Exception("Cannot roll back without a safe previous version");
    }finally{fixture.Close();}
  }
  static void CaptureCatalog(MainPanel panel,string file,int width,int height){
    panel.wideCards=width>=560;
    panel.Render();
    var rootVisual=(FrameworkElement)panel.Content;
    rootVisual.Measure(new Size(width,height));rootVisual.Arrange(new Rect(0,0,width,height));rootVisual.UpdateLayout();
    if(panel.check.ActualWidth<70||panel.search.ActualWidth<90)throw new Exception("Main actions disappeared in responsive layout");
    var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
    image.Render(rootVisual);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
    using(var output=File.Create(file))png.Save(output);
  }
  static void IllustrativeCatalog(MainPanel fixture){
    foreach(var item in fixture.tools.Where(t=>t.Name=="Slot"||t.Name=="Sync"||t.Name=="Link"||t.Name=="Mix")){
      item.Target=Assembly.GetExecutingAssembly().Location;
      item.VersionLabel="Установлено (только визуальная проверка)";
      item.Version=Catalog.Parse(ToolInstaller.KnownVersion(item.Name));
      if(item.Name=="Link"){item.Managed=true;item.Version=new Version(0,1,6,0);}
    }
  }
  static void VerifyAppearance(string output){
    var folder=Path.Combine(output,"appearance-fixture-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder,".hub-no-auto-update"),"preserve");
    File.WriteAllText(Path.Combine(folder,"tools-auto-enabled"),"preserve");
    var fixture=new MainPanel(folder,true,true);
    try{
      if(fixture.lightTheme||fixture.themePicker.SelectedIndex!=0||ReadLightTheme(folder))throw new Exception("Dark theme is not the default");
      IllustrativeCatalog(fixture);
      fixture.notice.Text="Версии проверены";
      CaptureCatalog(fixture,Path.Combine(output,"hub-theme-dark.png"),692,590);
      fixture.settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      if(fixture.settings.Visibility!=Visibility.Visible)throw new Exception("Settings are inaccessible");
      fixture.themePicker.SelectedIndex=1;
      if(!fixture.lightTheme||!ReadLightTheme(folder)||
        ((SolidColorBrush)fixture.Resources["HubWindow"]).Color!=Color.FromRgb(245,246,247))
        throw new Exception("Light theme did not update or persist");
      if(File.ReadAllText(Path.Combine(folder,".hub-no-auto-update"))!="preserve"||File.ReadAllText(Path.Combine(folder,"tools-auto-enabled"))!="preserve")
        throw new Exception("Theme overwrote update preferences");
      var reopened=new MainPanel(folder,true,true);
      try{
        if(!reopened.lightTheme||reopened.themePicker.SelectedIndex!=1)throw new Exception("New window did not restore light theme");
        IllustrativeCatalog(reopened);
        reopened.notice.Text="Версии проверены";
        CaptureCatalog(reopened,Path.Combine(output,"hub-theme-light.png"),692,590);
        CaptureCatalog(reopened,Path.Combine(output,"hub-theme-narrow-light.png"),320,475);
        reopened.settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CaptureCatalog(reopened,Path.Combine(output,"hub-theme-settings.png"),692,590);
        reopened.themePicker.SelectedIndex=0;
        if(reopened.lightTheme||ReadLightTheme(folder))throw new Exception("Dark theme was not restored");
        reopened.settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CaptureCatalog(reopened,Path.Combine(output,"hub-theme-narrow-dark.png"),320,475);
      }finally{reopened.Close();}
    }finally{fixture.Close();}
  }
  public void Verify(string directory){
    VerifyUpdateUX(directory);
    var chrome=WindowChrome.GetWindowChrome(this);
    if(chrome==null||chrome.ResizeBorderThickness!=new Thickness(12)||chrome.CaptionHeight!=40)throw new Exception("Resize hit area or caption");
    if(tools.Length!=8||!tools.Select(x=>x.Name).SequenceEqual(new[]{"Slot","Sync","Link","View","Blink","Mix","Space","Preset"}))throw new Exception("Catalog");
    if(Catalog.LatestFrom("{\"tag_name\":\"v0.1.10\"}")!=new Version(0,1,10,0)||Catalog.LatestFrom("{\"tag_name\":\"bad\"}")!=null)throw new Exception("Release parser");
    if(HubUpdate.ExactRelease(new Version(0,1,7,0))!="https://github.com/uvi0n/Hub/releases/download/v0.1.7/"||HubUpdate.ExactRelease(new Version(0,1,7,8))!=null)throw new Exception("Exact update URLs");
    if(list.Children.Count!=8||Icon==null)throw new Exception("Cards or embedded logo");
    foreach(var card in list.Children.OfType<Border>()){
      var tile=((Grid)card.Child).Children.OfType<Border>().Single();
      var appImage=tile.Child as Image;
      if(appImage==null||appImage.Source!=CardIcons[(string)card.Tag]||!CardIcons[(string)card.Tag].IsFrozen)
        throw new Exception("Original project icon is not decoded for "+card.Tag);
    }
    if(CardIcons.Values.Distinct().Count()!=8)throw new Exception("Project icon was reused");
    downloading="Sync";downloadStatus="Проверяю пакет…";Render();
    if(downloadText==null||downloadText.Text!=downloadStatus)throw new Exception("Download progress row");
    downloading=null;Render();
    OpenViewGuide(@"C:\Fixture\View\extension",false);
    if(viewGuide.Visibility!=Visibility.Visible||viewPath.Text!=@"C:\Fixture\View\extension"||!viewPath.IsReadOnly)throw new Exception("View guide");
    foreach(var width in new[]{320,790}){
      body.Measure(new Size(width,1200));body.Arrange(new Rect(0,0,width,body.DesiredSize.Height));
      if(viewGuide.ActualWidth>width||search.ActualWidth<90)throw new Exception("Responsive View guide");
    }
    search.Text="браузера";if(list.Children.Count!=1||!(list.Children[0] is Border))throw new Exception("Search");
    search.Clear();if(list.Children.Count!=8)throw new Exception("Search clear");
    foreach(var test in new[]{"АйФоН","ютуб DOTA","виджеты обои","удалёнка anydesk","громкость наушники","Space","очистка диске","dota 2 steam"}){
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
    if(Catalog.External().Any(x=>ToolInstaller.KnownVersion(x.Name)!=null))throw new Exception("External link exposed to installer");
    if(externalList.Children.OfType<Border>().Select(x=>x.Tag as string).SequenceEqual(new[]{"https://github.com/Flowseal/zapret-discord-youtube","https://github.com/Flowseal/tg-ws-proxy"})==false)
      throw new Exception("External links");
    search.Text="tg-ws-proxy";
    if(list.Children.Count!=0||externalList.Children.OfType<Border>().Count()!=1)throw new Exception("External link search");
    filter.SelectedIndex=(int)CatalogFilter.Download;
    if(externalList.Visibility!=Visibility.Collapsed)throw new Exception("External link shown in download filter");
    filter.SelectedIndex=(int)CatalogFilter.All;
    search.Clear();
    VerifyFilters(directory);
    VerifyAppearance(directory);
    VerifyManaged(directory);
    var mixProfile=Path.Combine(directory,"mix-fixture-"+Guid.NewGuid().ToString("N"));
    var mixFolder=Path.Combine(mixProfile,"tools","Mix","v"+ToolInstaller.KnownVersion("Mix"));
    var mixLauncher=Path.Combine(mixFolder,"Mix.Launcher.exe");
    Directory.CreateDirectory(mixFolder);
    File.WriteAllText(mixLauncher,"launcher stub");
    if(ToolInstaller.Installed(mixProfile,"Mix")!=null)throw new Exception("Incomplete Mix must not be launcher-ready");
    File.Copy(Assembly.GetExecutingAssembly().Location,Path.Combine(mixFolder,"Mix.exe"));
    File.WriteAllText(Path.Combine(mixFolder,"NAudio.Core.dll"),"library stub");
    File.WriteAllText(Path.Combine(mixFolder,"NAudio.Wasapi.dll"),"library stub");
    var mixTools=ReadCatalog(mixProfile,Path.Combine(mixProfile,"missing"),mixProfile,mixProfile);
    var mixTool=mixTools.Single(x=>x.Name=="Mix");
    if(!mixTool.Managed||mixTool.Target!=mixLauncher||mixTool.Version!=HubUpdate.Current)
      throw new Exception("Use Mix launcher but display payload version");
    if(UpdateQueue(new[]{fixture},null).Length!=0)throw new Exception("External updates must not be queued");
    if(!Resources.MergedDictionaries[0].Contains(typeof(System.Windows.Controls.Primitives.ScrollBar)))throw new Exception("Blue scroll skin missing");
    body.Measure(new Size(790,900));body.Arrange(new Rect(0,0,790,body.DesiredSize.Height));body.UpdateLayout();
    check.ApplyTemplate();if(check.Template.FindName("Surface",check)==null)throw new Exception("Style");
    viewGuide.Visibility=Visibility.Collapsed;
    var shell=(FrameworkElement)Content;
    foreach(var width in new[]{320,790}){
      wideCards=width>=560;Render();
      int height=width==320?475:660;
      shell.Measure(new Size(width,height));shell.Arrange(new Rect(0,0,width,height));shell.UpdateLayout();
      var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
      bitmap.Render(shell);
      var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
      using(var f=File.Create(Path.Combine(directory,width==320?"hub-preview-narrow.png":"hub-preview.png")))png.Save(f);
    }
    wideCards=true;Render();
    shell.Measure(new Size(790,1030));shell.Arrange(new Rect(0,0,790,1030));shell.UpdateLayout();
    var cardsBitmap=new RenderTargetBitmap(790,1030,96,96,PixelFormats.Pbgra32);
    cardsBitmap.Render(shell);
    var cardsPng=new PngBitmapEncoder();cardsPng.Frames.Add(BitmapFrame.Create(cardsBitmap));
    using(var file=File.Create(Path.Combine(directory,"hub-project-icons.png")))cardsPng.Save(file);
    File.WriteAllText(Path.Combine(directory,"hub-test.txt"),"PASS: exact official notes preview, manual acknowledgment, failure recovery button, original project icons, installable tools, external link isolation, search, usage filters, pinned update policy, legacy fallbacks, scoped shortcuts, rollback/uninstall with recoverable backups, compact WPF layout and light/dark theme persistence at 320/692/790px.\n"+String.Join("\n",tools.Select(x=>x.Name+": "+x.Available+" "+x.VersionLabel)));
  }
}
