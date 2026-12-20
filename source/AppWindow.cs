using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PrintDesk
{
    public sealed partial class AppWindow : Window
    {
        private readonly Brush Ink=ColorBrush("#EDF1F7"),Muted=ColorBrush("#AAB8C9"),Amber=ColorBrush("#9BE8FF"),Panel=ColorBrush("#131D39"),Line=ColorBrush("#304165");
        private readonly PrinterTransport printer=new PrinterTransport();
        private readonly SlicerService slicer=new SlicerService();
        private readonly Grid[] pages=new Grid[7];
        private readonly Button[] nav=new Button[7];
        private TextBlock connectionText,footerText,modelName,dimensions,fitText,engineText,jobName,jobDetails,printerState,nozzleReading,bedReading,temperatureCaption;
        private TextBox layer,infill,nozzle,bed,console,scaleInput,rotationX,rotationY,rotationZ;
        private ComboBox material,ports,baud;

        private Button sliceButton,cancelSlice,connectButton,startButton,pauseButton,resumeButton,cancelPrintButton,homeButton,heatButton,coolButton,disconnectButton,stopButton;
        private Button clogRecoveryButton;
        private CheckBox autoConnectToggle;
        private DispatcherTimer autoConnectTimer;
        private DateTime lastAutoConnectAttemptUtc=DateTime.MinValue;
        private TextBox clogLiftInput;
        private ProgressBar sliceProgress,printProgress;
        private Viewport3D viewport;
        private ModelVisual3D previewModel;
        private Border emptyPreview;
        private PerspectiveCamera camera;
        private StlModel model;
        private string gcodePath;
        private CancellationTokenSource sliceCancellation;
        private bool slicing,loading;
        private Point drag;
        private bool orbiting;
        private double yaw=42,pitch=30,distance=510;
        private int activePage;
        private ColumnDefinition navigationColumn;
        private Grid middleRoot;
        private Border sidebarFrame;
        private Grid workspaceRoot;
        private Button focusMonitorButton;
        private bool focusMonitor,sleepPreventionActive;
        private const uint ExecutionStateContinuous=0x80000000,ExecutionStateSystemRequired=0x00000001;
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint executionState);
        private TemperaturePlot plot;
        private StlModel originalModel;
        private GcodePreview toolpath;
        private bool toolpathMode;
        private Button toolpathButton;
        private Slider layerSlider;
        private StackPanel layerControls;
        private TextBlock layerCaption;
        private readonly string preparedName="prepared-"+Guid.NewGuid().ToString("N")+".stl";
        public AppWindow()
        {
            Title="Cosmic Orbit "+typeof(AppWindow).Assembly.GetName().Version.ToString(3)+" Community Beta by CosmicMonkeyDesigns · Ender-3 V3 SE";Width=1320;Height=900;MinWidth=600;MinHeight=500;WindowState=WindowState.Maximized;
            WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=ColorBrush("#080E23");Foreground=Ink;FontFamily=new FontFamily("Segoe UI");FontSize=14;
            try {string iconPath=System.IO.Path.Combine(Program.AppFolder,"CosmicOrbit.ico");if(!Program.SafeMode&&File.Exists(iconPath))Icon=BitmapDecoder.Create(new Uri(iconPath),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames.OrderBy(f=>Math.Abs(f.PixelWidth-48)).First();}catch(Exception ex){Program.Note("Optional icon: "+ex.Message);}
            Program.Note("Styles");try{LoadStyles();}catch(Exception e){Program.Note(e.ToString());}
            var root=new Grid{Background=Background};root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(82)});root.RowDefinitions.Add(new RowDefinition());root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(34)});Content=new ScrollViewer{Content=root,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,PanningMode=PanningMode.Both};
            root.MinWidth=1100;root.MinHeight=820;
            SizeChanged+=delegate{root.Width=Math.Max(1100,ActualWidth-30);root.Height=Math.Max(820,ActualHeight-55);};
            root.Children.Add(Header());
            middleRoot=new Grid();navigationColumn=new ColumnDefinition{Width=new GridLength(214)};middleRoot.ColumnDefinitions.Add(navigationColumn);middleRoot.ColumnDefinitions.Add(new ColumnDefinition());Grid.SetRow(middleRoot,1);root.Children.Add(middleRoot);
            sidebarFrame=Sidebar();middleRoot.Children.Add(sidebarFrame);workspaceRoot=new Grid{Margin=new Thickness(30,24,30,20)};Grid.SetColumn(workspaceRoot,1);middleRoot.Children.Add(workspaceRoot);
            Program.Note("Log");pages[4]=ConsolePage();
            Program.Note("Models");pages[0]=PreparePage();
            Program.Note("Printer");pages[1]=PrinterPage();
            Program.Note("Camera controls");pages[2]=CameraPage();
            Program.Note("Vision controls");pages[3]=VisionPage();
            Program.Note("Collection");pages[5]=CollectionPage();
            Program.Note("Home");pages[6]=WelcomePage();for(int i=0;i<7;i++)workspaceRoot.Children.Add(pages[i]);
            var footer=new Border{Background=ColorBrush("#101832"),BorderBrush=Line,BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(22,6,22,5)};
            footerText=Text("Ready. Select a task on Home.",12,Muted);footer.Child=footerText;Grid.SetRow(footer,2);root.Children.Add(footer);
            ShowPage(6);
            StateChanged+=delegate{showCameraFrames=activePage==2&&WindowState!=WindowState.Minimized;if(!showCameraFrames)cameraImage.Source=null;};
            PreviewKeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.F11){ToggleMonitorView();e.Handled=true;}};
            printer.Log+=delegate(string text){UI(delegate{Log(text);});};
            printer.StateChanged+=delegate{UI(UpdatePrinterState);};
            printer.Temperatures+=delegate(TemperatureUpdate t){UI(delegate{orbitTemperature=t;if(Finite(t.Nozzle)||Finite(t.Bed))orbitTemperatureUtc=DateTime.UtcNow;if(Finite(t.Nozzle))nozzleReading.Text=t.Nozzle.ToString("0.0",CultureInfo.InvariantCulture)+" °C";if(Finite(t.Bed))bedReading.Text=t.Bed.ToString("0.0",CultureInfo.InvariantCulture)+" °C";temperatureCaption.Text="Targets: nozzle "+Reading(t.NozzleTarget)+" °C  ·  bed "+Reading(t.BedTarget)+" °C";plot.Add(t.Nozzle,t.Bed);ObserveEmberTemperature(t);});};
            Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){
                if(activeDownloads>0){MessageBox.Show("A model import is running. Finish or cancel it before closing.","Import in progress");e.Cancel=true;return;}
                if(printer.Printing||printer.Paused){MessageBox.Show("A USB print is active. Keep Cosmic Orbit open until it finishes, or cancel the job and wait for cancellation to complete.","Print in progress",MessageBoxButton.OK,MessageBoxImage.Information);e.Cancel=true;return;}
                if(slicing){if(MessageBox.Show("Cancel slicing and close Cosmic Orbit?","Slicing in progress",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes){e.Cancel=true;return;}sliceCancellation.Cancel();}
                if(!HandleCameraClosing(e))return;
                RememberSliceProfile();try{SetThreadExecutionState(ExecutionStateContinuous);}catch{};
                if(visionSetupCancellation!=null)visionSetupCancellation.Cancel();vision.Dispose();if(printUiTimer!=null)printUiTimer.Stop();if(autoConnectTimer!=null)autoConnectTimer.Stop();printer.Dispose();
            };
            AllowDrop=true;DragOver+=delegate(object s,DragEventArgs e){e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
            Drop+=async delegate(object s,DragEventArgs e){var files=e.Data.GetData(DataFormats.FileDrop) as string[];if(files!=null&&files.Length>0)await LoadModelAsync(files[0]);};
            Program.Note("Services");Log("Cosmic Orbit started. Select a printer to connect.");
            Log("Stock Ender-3 V3 SE profile: 220 × 220 × 250 mm, 0.4 mm nozzle.");
            Log(slicer.Availability);UpdatePrinterState();InitializeCameraServices();InitializePrintProgress();InitializeVision();InitializeEmberEffects();StartAutoConnectWatcher();
        }
        public static Brush ColorBrush(string hex){var b=(SolidColorBrush)new BrushConverter().ConvertFromString(hex);b.Freeze();return b;}
        private void LoadStyles()
        {
            Resources=(ResourceDictionary)XamlReader.Parse(@"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
<Style TargetType='Button'><Setter Property='MinHeight' Value='48'/><Setter Property='Foreground' Value='#EDF1F7'/><Setter Property='Background' Value='#1C2A4D'/><Setter Property='BorderBrush' Value='#3A4C77'/><Setter Property='BorderThickness' Value='1'/><Setter Property='Padding' Value='14,10'/><Setter Property='FontSize' Value='14'/><Setter Property='FontWeight' Value='SemiBold'/><Setter Property='Cursor' Value='Hand'/><Setter Property='HorizontalContentAlignment' Value='Center'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='chrome' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='12' Padding='{TemplateBinding Padding}'><ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='chrome' Property='BorderBrush' Value='#9BE8FF'/></Trigger><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='chrome' Property='BorderBrush' Value='#9BE8FF'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='chrome' Property='Opacity' Value='.75'/></Trigger><Trigger Property='IsEnabled' Value='False'><Setter TargetName='chrome' Property='Opacity' Value='.38'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType='TextBox'><Setter Property='MinHeight' Value='48'/><Setter Property='Foreground' Value='#EDF1F7'/><Setter Property='Background' Value='#131D39'/><Setter Property='BorderBrush' Value='#3A4C77'/><Setter Property='BorderThickness' Value='1'/><Setter Property='Padding' Value='10,8'/><Setter Property='FontSize' Value='15'/><Setter Property='CaretBrush' Value='#9BE8FF'/><Setter Property='SelectionBrush' Value='#345F95'/></Style>
<Style TargetType='CheckBox'><Setter Property='MinHeight' Value='48'/><Setter Property='VerticalContentAlignment' Value='Center'/><Setter Property='Foreground' Value='#EDF1F7'/><Setter Property='FontSize' Value='14'/><Setter Property='Margin' Value='0,9,0,9'/></Style>
<Style TargetType='ProgressBar'><Setter Property='BorderThickness' Value='0'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ProgressBar'><Border Background='{TemplateBinding Background}' CornerRadius='12'><Grid x:Name='PART_Track' ClipToBounds='True'><Border x:Name='PART_Indicator' Background='{TemplateBinding Foreground}' HorizontalAlignment='Left' CornerRadius='12'/></Grid></Border><ControlTemplate.Triggers><Trigger Property='IsIndeterminate' Value='True'><Setter TargetName='PART_Indicator' Property='Opacity' Value='.4'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType='ComboBox'><Setter Property='MinHeight' Value='48'/><Setter Property='FontSize' Value='14'/><Setter Property='Padding' Value='12,8'/><Setter Property='Foreground' Value='#EDF1F7'/><Setter Property='Background' Value='#1C2A4D'/><Setter Property='BorderBrush' Value='#3A4C77'/><Setter Property='BorderThickness' Value='1'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'><Grid><Border x:Name='shell' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8'/><ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'><ToggleButton.Template><ControlTemplate TargetType='ToggleButton'><Border Background='Transparent'><Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,14,0' Data='M 0 0 L 5 5 L 10 0' Stroke='#AAB8C9' StrokeThickness='2'/></Border></ControlTemplate></ToggleButton.Template></ToggleButton><ContentPresenter IsHitTestVisible='False' Margin='12,4,35,4' VerticalAlignment='Center' Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' ContentTemplateSelector='{TemplateBinding ItemTemplateSelector}'/><Popup x:Name='PART_Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'><Border MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}' Background='#131D39' BorderBrush='#3A4C77' BorderThickness='1' CornerRadius='8'><ScrollViewer CanContentScroll='True'><ItemsPresenter/></ScrollViewer></Border></Popup></Grid><ControlTemplate.Triggers><Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='shell' Property='BorderBrush' Value='#9BE8FF'/></Trigger><Trigger Property='IsEnabled' Value='False'><Setter TargetName='shell' Property='Opacity' Value='.4'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType='ScrollViewer'><Setter Property='PanningMode' Value='Both'/></Style>
<Style TargetType='ScrollBar'><Setter Property='MinWidth' Value='24'/><Setter Property='MinHeight' Value='24'/></Style>
<Style TargetType='ComboBoxItem'><Setter Property='MinHeight' Value='48'/><Setter Property='FontSize' Value='15'/><Setter Property='Foreground' Value='#EDF1F7'/><Setter Property='Background' Value='#131D39'/><Setter Property='Padding' Value='12,8'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'><Border x:Name='item' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter VerticalAlignment='Center'/></Border><ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='item' Property='Background' Value='#21365B'/></Trigger><Trigger Property='IsSelected' Value='True'><Setter TargetName='item' Property='Background' Value='#304165'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType='ListBoxItem'><Setter Property='MinHeight' Value='56'/><Setter Property='Foreground' Value='#EDF1F7'/></Style>
<Style TargetType='Slider'><Setter Property='MinHeight' Value='48'/></Style>
</ResourceDictionary>");
        }
        private TextBlock Text(string text,double size=14,Brush color=null){return new TextBlock{Text=text,FontSize=size,Foreground=color??Ink,TextWrapping=TextWrapping.Wrap};}
        private Button Button(string label,Action action,bool primary=false){var b=new Button{Content=label};if(primary){b.Background=Amber;b.Foreground=ColorBrush("#07182C");b.BorderBrush=Amber;}b.Click+=delegate{try{action();}catch(Exception ex){Fail(ex);}};return b;}
        private Border Card(UIElement child,Thickness? padding=null){var gradient=new LinearGradientBrush(Color.FromRgb(22,34,63),Color.FromRgb(15,24,46),90);return new Border{Background=gradient,BorderBrush=ColorBrush("#344A73"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=padding??new Thickness(20),Child=child};}
        private StackPanel Stack(params UIElement[] children){var p=new StackPanel();foreach(var c in children)p.Children.Add(c);return p;}
        private FrameworkElement Gap(double height=12){return new Border{Height=height};}
        private Grid Header()
        {
            var g=new Grid{Background=ColorBrush("#101832"),ClipToBounds=true};g.ColumnDefinitions.Add(new ColumnDefinition());g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            emberHeader=new EmberField();Grid.SetColumnSpan(emberHeader,2);g.Children.Add(emberHeader);
            var title=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(24,0,0,0)};
            var logo=new Image{Width=40,Height=40,Margin=new Thickness(0,0,12,0),Source=Icon};
            title.Children.Add(logo);title.Children.Add(new TextBlock{Text="Cosmic",Foreground=Ink,FontSize=27,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});title.Children.Add(new TextBlock{Text=" Orbit",FontSize=27,Foreground=Amber,VerticalAlignment=VerticalAlignment.Center});title.Children.Add(new TextBlock{Text="  /  COMMUNITY BETA",FontSize=11,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,3,0,0)});g.Children.Add(title);
            connectionText=Text("●  Printer offline",13,Muted);var badge=new Border{BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(15),Padding=new Thickness(14,7,14,7),VerticalAlignment=VerticalAlignment.Center,Child=connectionText};cameraBadgeText=Text("Camera off",12,Muted);cameraBadge=new Border{BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(15),Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed,Child=cameraBadgeText,Cursor=Cursors.Hand};cameraBadge.MouseLeftButtonDown+=delegate{ShowPage(2);};var indicators=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,28,0)};focusMonitorButton=Button("⛶  Focus monitor",ToggleMonitorView);focusMonitorButton.MinHeight=38;focusMonitorButton.Padding=new Thickness(12,6,12,6);focusMonitorButton.FontSize=12;focusMonitorButton.Margin=new Thickness(0,0,10,0);visionAlertBadge=new Border{BorderBrush=ColorBrush("#FF9C92"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(15),Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed,Child=Text("Possible print failure",12,ColorBrush("#FF9C92")),Cursor=Cursors.Hand};visionAlertBadge.MouseLeftButtonDown+=delegate{ShowPage(3);};indicators.Children.Add(focusMonitorButton);indicators.Children.Add(visionAlertBadge);indicators.Children.Add(cameraBadge);indicators.Children.Add(badge);Grid.SetColumn(indicators,1);g.Children.Add(indicators);return g;
        }
        private Border Sidebar()
        {
            var g=new Grid{Margin=new Thickness(16,24,16,22)};g.RowDefinitions.Add(new RowDefinition());g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var p=Stack(Text("WORKSPACE",11,Muted),Gap(14));string[] labels={"Prepare & print","Printer & monitor","Camera & timelapse","Print health","Activity log","My collection","Home"};
            foreach(int i in new[]{6,2,0,1,5,3,4}){int n=i;nav[i]=Button(labels[i],delegate{ShowPage(n);});nav[i].HorizontalContentAlignment=HorizontalAlignment.Left;nav[i].Margin=new Thickness(0,0,0,10);nav[i].Padding=new Thickness(9,13,9,13);nav[i].FontSize=13;p.Children.Add(nav[i]);}
            g.Children.Add(new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,PanningMode=PanningMode.VerticalOnly});

            p.Children.Add(CreateEmberControls());
            var device=Stack(Text("YOUR PRINTER",10,Amber),Gap(8),Text("Ender-3 V3 SE",16),Gap(6),Text("220 × 220 × 250 mm\n0.4 mm nozzle · stock firmware",12,Muted),Gap(16),Text("WINDOWS DESKTOP\nPrototype "+typeof(AppWindow).Assembly.GetName().Version.ToString(3),10,Muted));
            var support=Button("Support on Ko-fi",delegate{
                const string url="https://ko-fi.com/cosmicmonkey";
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true});}
                catch(Exception){MessageBox.Show(this,"Open this link in your browser to support Cosmic Orbit.\n\n"+url,"Support on Ko-fi",MessageBoxButton.OK,MessageBoxImage.Information);}
            });
            support.ToolTip="Optional tip for CosmicMonkeyDesigns. Opens ko-fi.com/cosmicmonkey in your browser.";
            support.FontSize=13;support.MinHeight=34;support.Padding=new Thickness(6,5,6,5);
            support.Margin=new Thickness(0,12,0,0);support.Foreground=ColorBrush("#B6D8FF");support.BorderBrush=ColorBrush("#72A4F2");
            device.Children.Add(support);
            Grid.SetRow(device,1);g.Children.Add(device);
            return new Border{Background=ColorBrush("#101832"),BorderBrush=Line,BorderThickness=new Thickness(0,0,1,0),Child=g};
        }
        private void ShowPage(int page){
            if(page<0||page>=pages.Length)return;
            activePage=page;showCameraFrames=page==2&&WindowState!=WindowState.Minimized;
            if(!showCameraFrames)cameraImage.Source=null;
            if(page==2){RefreshCameras();QueueCameraPreview();}
            if(page==1&&!printer.Connected&&!printer.Connecting)RefreshPorts();
            if(page==0||page==5){galleryTimer.Start();if(page==5)RenderCollection();RefreshGalleryOnDemand();}
            else galleryTimer.Stop();
            if(page!=5)collectionTiles.Children.Clear();
            if(page!=5&&page!=0)thumbnails.Clear();
            for(int i=0;i<7;i++){pages[i].Visibility=i==page?Visibility.Visible:Visibility.Collapsed;nav[i].Background=i==page?ColorBrush("#21365B"):ColorBrush("#101832");nav[i].Foreground=i==page?Ink:Muted;nav[i].BorderBrush=i==page?ColorBrush("#76BBED"):ColorBrush("#101832");}}
        private async void RefreshGalleryOnDemand(){await RefreshGallery();}
        private void ToggleMonitorView(){focusMonitor=!focusMonitor;if(navigationColumn==null)return;if(focusMonitor)ShowPage(1);navigationColumn.Width=new GridLength(focusMonitor?0:214);sidebarFrame.Visibility=focusMonitor?Visibility.Collapsed:Visibility.Visible;workspaceRoot.Margin=focusMonitor?new Thickness(18,12,18,12):new Thickness(30,24,30,20);focusMonitorButton.Content=focusMonitor?"↙  Exit monitor":"⛶  Focus monitor";SetFooter(focusMonitor?"Monitor mode · F11 exits · printer status remains visible":"Monitor mode closed.");}        private Grid PreparePage()
        {
            var page=new Grid();page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});page.RowDefinitions.Add(new RowDefinition());page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            page.Children.Add(Gallery());
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(20)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(280)});Grid.SetRow(body,1);page.Children.Add(body);
            var left=new Grid();left.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});left.RowDefinitions.Add(new RowDefinition());left.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var toolbar=new DockPanel{Margin=new Thickness(0,0,0,12)};var import=Button("Import model…",async delegate{var d=new OpenFileDialog{Filter="Print models (*.stl;*.3mf)|*.stl;*.3mf",Title="Choose a model"};if(d.ShowDialog(this)==true)await LoadModelAsync(d.FileName);},true);DockPanel.SetDock(import,Dock.Right);toolbar.Children.Add(import);var resetView=Button("Reset view",delegate{yaw=42;pitch=30;distance=510;UpdateCamera();});resetView.Margin=new Thickness(0,0,8,0);DockPanel.SetDock(resetView,Dock.Right);toolbar.Children.Add(resetView);toolpathButton=Button("Layer preview",delegate{toolpathMode=!toolpathMode;if(toolpathMode)RenderToolpath();else RenderModel();});toolpathButton.IsEnabled=false;toolpathButton.Margin=new Thickness(0,0,8,0);DockPanel.SetDock(toolpathButton,Dock.Right);toolbar.Children.Add(toolpathButton);modelName=Text("No model loaded",15);modelName.VerticalAlignment=VerticalAlignment.Center;modelName.Margin=new Thickness(0,0,8,0);toolbar.Children.Add(modelName);left.Children.Add(toolbar);
            var preview=new Grid{ClipToBounds=true,Background=ColorBrush("#131D39")};viewport=new Viewport3D{ClipToBounds=true};preview.Children.Add(viewport);BuildBed();
            emptyPreview=new Border{IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,Child=Stack(new TextBlock{Text="＋",FontSize=45,Foreground=Amber,HorizontalAlignment=HorizontalAlignment.Center},Text("Select a model above or drop an STL or 3MF",19),Gap(6),Text("The bed is shown at actual scale.",12,Muted))};preview.Children.Add(emptyPreview);
            var previewCard=Card(preview,new Thickness(0));Grid.SetRow(previewCard,1);left.Children.Add(previewCard);
            var info=Stack(Gap(12));dimensions=Text("Build area: 220 × 220 × 250 mm",13,Muted);fitText=Text("Drag to orbit · scroll to zoom",12,Muted);info.Children.Add(dimensions);info.Children.Add(Gap(3));info.Children.Add(fitText);
            var transformations=new WrapPanel{Margin=new Thickness(0,10,0,0)};
            scaleInput=TransformInput(transformations,"Size %","100",58);rotationX=TransformInput(transformations,"X °","0",48);rotationY=TransformInput(transformations,"Y °","0",48);rotationZ=TransformInput(transformations,"Z °","0",48);
            var apply=Button("Apply",async delegate{await ApplyTransformAsync();});apply.Margin=new Thickness(4,18,0,0);apply.Padding=new Thickness(10,8,10,8);transformations.Children.Add(apply);var reset=Button("Reset",async delegate{scaleInput.Text="100";rotationX.Text=rotationY.Text=rotationZ.Text="0";await ApplyTransformAsync();});reset.Margin=new Thickness(6,18,0,0);reset.Padding=new Thickness(10,8,10,8);transformations.Children.Add(reset);info.Children.Add(transformations);
            layerCaption=Text("",12,Amber);layerSlider=new Slider{Minimum=0,Maximum=1,Value=0,IsSnapToTickEnabled=true,TickFrequency=1,Margin=new Thickness(0,7,0,0)};layerSlider.ValueChanged+=delegate{if(toolpathMode)RenderToolpath();};layerControls=Stack(Gap(8),layerCaption,layerSlider);layerControls.Visibility=Visibility.Collapsed;info.Children.Add(layerControls);
            Grid.SetRow(info,2);left.Children.Add(info);body.Children.Add(left);
            var settings=SlicerSettings();
            settings.Children.Add(Gap(8));
            galleryPrint=Button("Prepare & print…",async delegate{await SliceAsync(true);},true);settings.Children.Add(galleryPrint);settings.Children.Add(Gap(6));sliceButton=Button("Slice & save G-code",async delegate{await SliceAsync();},true);settings.Children.Add(sliceButton);settings.Children.Add(Gap(8));fullSlicer=Button("Open in Creality Print…",async delegate{await OpenFullSlicerAsync();});fullSlicer.ToolTip="Open this model in the full slicer. Choose its print settings there.";settings.Children.Add(fullSlicer);settings.Children.Add(Gap(8));cancelSlice=Button("Cancel slicing",delegate{if(sliceCancellation!=null)sliceCancellation.Cancel();});cancelSlice.Visibility=Visibility.Collapsed;settings.Children.Add(cancelSlice);
            sliceProgress=new ProgressBar{Height=4,Margin=new Thickness(0,12,0,12),IsIndeterminate=true,Visibility=Visibility.Collapsed,Foreground=Amber,Background=Line};settings.Children.Add(sliceProgress);engineText=Text(slicer.Availability,11,Muted);settings.Children.Add(engineText);
            var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=Card(settings)};Grid.SetColumn(scroll,2);body.Children.Add(scroll);
            var jobGrid=new Grid();jobGrid.ColumnDefinitions.Add(new ColumnDefinition());jobGrid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            jobName=Text("Your next print",16);jobDetails=Text("Slice a model, or open G-code you already prepared.",12,Muted);jobDetails.Margin=new Thickness(0,5,12,0);jobGrid.Children.Add(Stack(jobName,jobDetails));
            var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};var open=Button("Open G-code",OpenGcode);open.Margin=new Thickness(0,0,8,0);actions.Children.Add(open);actions.Children.Add(Button("Show in folder",ShowJobFolder));Grid.SetColumn(actions,1);jobGrid.Children.Add(actions);var jobCard=Card(jobGrid,new Thickness(18));jobCard.Margin=new Thickness(0,20,0,0);Grid.SetRow(jobCard,2);page.Children.Add(jobCard);sliceButton.IsEnabled=false;return page;
        }
        private TextBox Input(StackPanel panel,string label,string initial){panel.Children.Add(Text(label,12,Muted));panel.Children.Add(Gap(5));var t=new TextBox{Text=initial};panel.Children.Add(t);panel.Children.Add(Gap(12));return t;}
        private TextBox TransformInput(WrapPanel panel,string label,string initial,double width){var stack=Stack(Text(label,10,Muted));stack.Margin=new Thickness(0,0,8,0);var text=new TextBox{Text=initial,Width=width,FontSize=12,Padding=new Thickness(7,7,7,7),Margin=new Thickness(0,4,0,0)};stack.Children.Add(text);panel.Children.Add(stack);return text;}
        private Grid PrinterPage()
        {
            var page=new Grid();page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});page.RowDefinitions.Add(new RowDefinition());
            page.Children.Add(Stack(Text("COSMIC ORBIT   /   MISSION CONTROL",11,Amber),Gap(6),Text("Ender-3 V3 SE",25,Ink),Gap(20)));
            var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(scroll,1);page.Children.Add(scroll);var content=Stack();scroll.Content=content;
            var jobPanel=PrintJobCard(); var logPanel=PrintEventsCard(); var calibration=ZOffsetCard();
            var row=new Grid();row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(16)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(320)});
            var conn=Stack(Text("USB CONNECTION",11,Amber),Gap(10),Text("Plug in the USB data cable and close other printer apps.",12,Muted),Gap(10));
            autoConnectToggle=new CheckBox{Content="Reconnect to this port this session",IsChecked=false};autoConnectToggle.Checked+=delegate{lastAutoConnectAttemptUtc=DateTime.MinValue;};conn.Children.Add(autoConnectToggle);conn.Children.Add(Gap(8));printerState=Text("Waiting for printer USB…",12,Muted);conn.Children.Add(printerState);conn.Children.Add(Gap(10));
            var manual=Stack(Text("Choose the printer's USB serial port. Auto-connect retries only the selected port. Verify it belongs to your printer.",11,Muted),Gap(8));
            var inputs=new Grid();inputs.ColumnDefinitions.Add(new ColumnDefinition());inputs.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});inputs.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(105)});ports=new ComboBox{MinWidth=120};ports.SelectionChanged+=delegate{if(!updatingPort)chosenPort=ports.SelectedItem as string;};baud=new ComboBox{ItemsSource=new[]{"115200","250000"},SelectedIndex=0};inputs.Children.Add(ports);Grid.SetColumn(baud,2);inputs.Children.Add(baud);manual.Children.Add(inputs);manual.Children.Add(Gap(10));
            var buttons=new WrapPanel();connectButton=Button("Connect",Connect,true);var refresh=Button("Refresh ports",RefreshPorts);refresh.Margin=new Thickness(8,0,0,0);disconnectButton=Button("Disconnect",delegate{if(autoConnectToggle!=null)autoConnectToggle.IsChecked=false;printer.Disconnect();});disconnectButton.Margin=new Thickness(8,0,0,0);buttons.Children.Add(connectButton);buttons.Children.Add(refresh);buttons.Children.Add(disconnectButton);manual.Children.Add(buttons);
            conn.Children.Add(new Expander{Header="Connection settings",IsExpanded=true,Content=manual,Margin=new Thickness(0,8,0,0)});row.Children.Add(Card(conn));
            var note=Card(Stack(Text("PRINTING WITHOUT USB",11,Amber),Gap(12),Text("Save G-code to your storage card, safely eject it, then start the print on the printer.",14),Gap(12),Text("USB printing keeps this PC and app involved for the entire print. Stock USB support still needs testing on your printer.",12,Muted)));Grid.SetColumn(note,2);row.Children.Add(note);content.Children.Add(row);content.Children.Add(Gap(16));content.Children.Add(jobPanel);content.Children.Add(Gap(12));
            var temps=new Grid();temps.ColumnDefinitions.Add(new ColumnDefinition());temps.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(16)});temps.ColumnDefinitions.Add(new ColumnDefinition());nozzleReading=Text("— °C",34);bedReading=Text("— °C",34);temps.Children.Add(Card(Stack(Text("NOZZLE",11,Amber),Gap(8),nozzleReading)));var bedCard=Card(Stack(Text("HEATED BED",11,Amber),Gap(8),bedReading));Grid.SetColumn(bedCard,2);temps.Children.Add(bedCard);content.Children.Add(temps);content.Children.Add(Gap(16));
            plot=new TemperaturePlot{Height=140};temperatureCaption=Text("Waiting for real temperature readings",12,Muted);content.Children.Add(Card(Stack(plot,Gap(8),temperatureCaption)));content.Children.Add(Gap(16));
            var controls=Stack(Text("PRINTER CONTROLS",11,Amber),Gap(12));var controlButtons=new WrapPanel();homeButton=Button("Home axes…",delegate{if(Confirm("Home the printer axes?","The toolhead and bed will move. Clear the bed and confirm the printer is idle."))printer.Home();});heatButton=Button("Heat to settings…",delegate{int n=ReadInt(nozzle.Text,0,260,"Nozzle temperature"),b=ReadInt(bed.Text,0,100,"Bed temperature");if(Confirm("Heat the printer?",String.Format("Nozzle: {0} °C\nBed: {1} °C\nChange these values under Prepare & print → More slicer settings → Temperatures.",n,b)))printer.SetTemperatures(n,b);});coolButton=Button("Turn heaters off",delegate{printer.Cooldown();});stopButton=Button("Emergency stop…",delegate{if(Confirm("Send emergency stop?","This sends M112 immediately and ends the connection. It depends on the firmware and connection; use the printer's power switch if it does not respond."))printer.EmergencyStop();});stopButton.Background=ColorBrush("#5A2930");stopButton.BorderBrush=ColorBrush("#8D3D47");foreach(var b in new[]{homeButton,heatButton,coolButton,stopButton}){b.Margin=new Thickness(0,0,8,6);controlButtons.Children.Add(b);}controls.Children.Add(controlButtons);content.Children.Add(Card(controls));content.Children.Add(Gap(16));
            var print=Stack(Text("USB PRINT",11,Amber),Gap(10),Text("Uses the G-code selected in Prepare & print.",12,Muted),Gap(10));var printButtons=new WrapPanel();startButton=Button("Start selected job…",delegate{if(gcodePath==null)throw new InvalidOperationException("Slice or open a G-code file first.");if(Confirm("Start this USB print?",System.IO.Path.GetFileName(gcodePath)+"\n\nThe printer will heat and move. Keep this app and PC running, and prevent sleep until it finishes.")){printProgress.Value=0;var preview=ToolpathMatchesSelection(gcodePath)?selectedToolpathLoad:null;printer.StartPrint(gcodePath);countedUsbSession=printer.CurrentJob.SessionId;countedUsbProfile=ToolpathMatchesSelection(gcodePath)?slicedProfileKey:null;AttachPrintPlan(ToolpathMatchesSelection(gcodePath)?preview:null,printer.CurrentJob.SessionId);}},true);pauseButton=Button("Pause feed",delegate{printer.Pause();});resumeButton=Button("Resume",delegate{printer.Resume();});clogLiftInput=new TextBox{Text="2",Width=54,MinHeight=40,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};clogRecoveryButton=Button("Pause & lift for clog",delegate{double lift=ReadDouble(clogLiftInput.Text,0.5,5,"Z lift");if(Confirm("Pause and lift for clog clearing?","The app waits for buffered moves, then lifts Z by "+lift.ToString("0.0",CultureInfo.InvariantCulture)+" mm. Clear the clog, then press Return & resume to lower the nozzle and continue."))printer.PauseAndLiftForClog(lift);});cancelPrintButton=Button("Cancel job…",delegate{if(Confirm("Cancel the USB job?","File streaming stops and heater-off commands are queued. A blocking firmware command may delay them. Cancel queues a return move if the head is raised for clog clearing."))printer.CancelPrint();});foreach(var b in new[]{startButton,pauseButton,clogRecoveryButton,resumeButton,cancelPrintButton}){b.Margin=new Thickness(0,0,8,6);printButtons.Children.Add(b);}printButtons.Children.Add(Text("Z lift (mm)",11,Muted));printButtons.Children.Add(clogLiftInput);print.Children.Add(printButtons);printProgress=new ProgressBar{Minimum=0,Maximum=100,Height=6,Margin=new Thickness(0,16,0,8),Foreground=Amber,Background=Line};print.Children.Add(printProgress);print.Children.Add(Text("Progress uses acknowledged G-code. Clog recovery waits for buffered motion, lifts Z, then lowers it before continuing the file.",11,Muted));content.Children.Add(Card(print));content.Children.Add(Gap(14));content.Children.Add(logPanel);
            content.Children.Add(new Expander{Header="Advanced · Z offset",Content=calibration});return page;
        }
        private Grid ConsolePage()
        {
            var p=new Grid();p.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});p.RowDefinitions.Add(new RowDefinition());var h=Stack(Text("A useful record, without the guesswork.",28),Gap(6),Text("Connection messages, slicer output, and printer responses.",14,Muted),Gap(16));var bar=new WrapPanel();bar.Children.Add(Button("Copy log",delegate{Clipboard.SetText(console.Text);}));var clear=Button("Clear view",delegate{console.Clear();});clear.Margin=new Thickness(8,0,0,0);bar.Children.Add(clear);h.Children.Add(bar);h.Children.Add(Gap(16));p.Children.Add(h);
            console=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new FontFamily("Consolas"),FontSize=12,Padding=new Thickness(16)};Grid.SetRow(console,1);p.Children.Add(console);return p;
        }
        private void BuildBed()
        {
            var group=new Model3DGroup();group.Children.Add(new AmbientLight(Color.FromRgb(100,105,115)));group.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-2,-1)));group.Children.Add(new DirectionalLight(Color.FromRgb(150,170,200),new Vector3D(1,-.5,1)));
            AddBox(group,0,-2,-220,220,2,220,"#142946");
            for(int i=0;i<=220;i+=20){AddBox(group,i,-.05,-220,.35,.1,220,"#365279");AddBox(group,0,-.05,-i,220,.1,.35,"#365279");}
            AddBox(group,0,.1,0,23,.8,1.2,"#D98177");AddBox(group,0,.1,-23,1.2,.8,23,"#7CAB97");AddBox(group,0,.1,0,1.2,23,1.2,"#81A4D1");viewport.Children.Add(new ModelVisual3D{Content=group});
            previewModel=new ModelVisual3D();viewport.Children.Add(previewModel);camera=new PerspectiveCamera{FieldOfView=42};viewport.Camera=camera;UpdateCamera();
            viewport.SizeChanged+=delegate{UpdateCamera();};
            viewport.IsManipulationEnabled=true;
            viewport.ManipulationStarting+=delegate(object sender,ManipulationStartingEventArgs e){e.Mode=ManipulationModes.Translate|ManipulationModes.Scale;e.ManipulationContainer=viewport;e.Handled=true;};
            viewport.ManipulationDelta+=delegate(object sender,ManipulationDeltaEventArgs e){
                yaw+=e.DeltaManipulation.Translation.X*.5;
                pitch=Math.Max(8,Math.Min(82,pitch+e.DeltaManipulation.Translation.Y*.4));
                double scale=e.DeltaManipulation.Scale.X;
                if(scale>0)distance=Math.Max(160,Math.Min(1100,distance/scale));
                UpdateCamera();e.Handled=true;
            };
            viewport.MouseDown+=delegate(object s,MouseButtonEventArgs e){if(e.StylusDevice==null&&e.ChangedButton==MouseButton.Left){orbiting=true;drag=e.GetPosition(viewport);viewport.CaptureMouse();}};
            viewport.MouseMove+=delegate(object s,MouseEventArgs e){if(orbiting){var p=e.GetPosition(viewport);yaw+=(p.X-drag.X)*.5;pitch=Math.Max(8,Math.Min(82,pitch+(p.Y-drag.Y)*.4));drag=p;UpdateCamera();}};
            viewport.MouseUp+=delegate{orbiting=false;viewport.ReleaseMouseCapture();};viewport.MouseWheel+=delegate(object s,MouseWheelEventArgs e){distance=Math.Max(160,Math.Min(1100,distance*(e.Delta>0?.9:1.1)));UpdateCamera();};
        }
        private void UpdateCamera(){double a=yaw*Math.PI/180,b=pitch*Math.PI/180;double aspect=viewport.ActualWidth/Math.Max(1,viewport.ActualHeight);double adjusted=distance*Math.Max(1,aspect/1.45);var target=new Point3D(110,48,-110);camera.Position=new Point3D(target.X+adjusted*Math.Cos(a)*Math.Cos(b),target.Y+adjusted*Math.Sin(b),target.Z+adjusted*Math.Sin(a)*Math.Cos(b));camera.LookDirection=target-camera.Position;camera.UpDirection=new Vector3D(0,1,0);}
        private static void AddBox(Model3DGroup group,double x,double y,double z,double w,double h,double d,string color)
        {
            var m=new MeshGeometry3D();foreach(var p in new[]{new Point3D(x,y,z),new Point3D(x+w,y,z),new Point3D(x+w,y+h,z),new Point3D(x,y+h,z),new Point3D(x,y,z+d),new Point3D(x+w,y,z+d),new Point3D(x+w,y+h,z+d),new Point3D(x,y+h,z+d)})m.Positions.Add(p);
            foreach(int i in new[]{0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,3,7,6,3,6,2,0,4,7,0,7,3,1,2,6,1,6,5})m.TriangleIndices.Add(i);
            var material=new DiffuseMaterial(ColorBrush(color));group.Children.Add(new GeometryModel3D(m,material){BackMaterial=material});
        }
        public async Task LoadModelAsync(string path)
        {
            if(slicing||loading){MessageBox.Show("Wait for the current import or slice to finish.","Cosmic Orbit");return;}
            if(!IsModel(path)){MessageBox.Show("Choose an STL or 3MF file.","Import model");return;}
            loading=true; galleryList.IsEnabled=false; sliceButton.IsEnabled=false; galleryPrint.IsEnabled=false;
            model=originalModel=null; RenderModel(); modelName.Text="Reading model…"; dimensions.Text=""; fitText.Text="";
            string temp=null;
            try{
                temp=Path.Combine(Program.DataFolder,"import-"+Guid.NewGuid().ToString("N")+".stl");
                var loaded=await Task.Run(delegate{
                    if(path.EndsWith(".3mf",StringComparison.OrdinalIgnoreCase)) ThreeMf.Convert(path,temp);
                    else { if(new FileInfo(path).Length>200L*1024*1024)throw new InvalidDataException("STL exceeds 200 MB."); File.Copy(path,temp); }
                    return StlModel.Load(temp??path);
                });
                DeleteTemp(importedTemp); importedTemp=temp; temp=null;
                model=originalModel=loaded;modelName.Text=System.IO.Path.GetFileName(path);scaleInput.Text="100";rotationX.Text=rotationY.Text=rotationZ.Text="0";RenderModel();ShowPage(0);SetFooter(loaded.Fits?"Model ready. Choose your settings, then slice.":"Model is too large for this printer.");Log("Imported "+path+" · "+loaded.Dimensions);
            }catch(Exception ex){modelName.Text="Import failed";Fail(ex);}finally{DeleteTemp(temp);loading=false;galleryList.IsEnabled=true;sliceButton.IsEnabled=model!=null&&model.Fits&&!slicing;UpdatePrinterState();}
        }
        private async Task SliceAsync(bool quick=false)
        {
            if(loading||slicing)return;
            await ApplyTransformAsync();
            if(model==null||!model.Fits)throw new InvalidOperationException("Import a model that fits your printer first.");
            if(printer.Printing||printer.Paused||printer.CardPrinting)
                throw new InvalidOperationException("Finish the active print before slicing a new job.");
            var options=ReadSliceSettings();
            string profileKey=SliceProfileStore.Key(options.Material,sliceQuality.SelectedIndex);
            bool useEco=ecoFilament.IsChecked==true;
            string name=Path.GetFileNameWithoutExtension(modelName.Text);
            string output;
            if(quick)
            {
                if(!printer.Connected||printer.Busy) throw new InvalidOperationException("Connect an idle printer over USB first.");
                output=Path.Combine(Program.DataFolder,"Gallery jobs",Guid.NewGuid().ToString("N"),name+"_SE.gcode");
            }
            else
            {
                var save=new SaveFileDialog{Filter="Printer G-code (*.gcode)|*.gcode",FileName=name+"_SE.gcode",InitialDirectory=Program.DataFolder};
                if(save.ShowDialog(this)!=true)return;
                output=save.FileName;
            }
            if(printer.Printing||printer.Paused||printer.CardPrinting)
                throw new InvalidOperationException("Finish the active print before slicing a new job.");
            RememberSliceProfile();
            bool ready=false;
            galleryList.IsEnabled=false;galleryPrint.IsEnabled=false;fullSlicer.IsEnabled=false;
            slicing=true;sliceCancellation=new CancellationTokenSource();sliceButton.IsEnabled=false;cancelSlice.Visibility=Visibility.Visible;sliceProgress.Visibility=Visibility.Visible;SetFooter("Slicing with the Ender-3 V3 SE profile…");
            try{var result=await slicer.SliceAsync(model.Path,output,options,delegate(string s){UI(delegate{Log(s);});},sliceCancellation.Token);SetJob(result.GcodePath,(useEco?"Decorative Eco · ":"")+result.Summary);CountSavedSlice(profileKey);if(useEco)ecoFilament.IsChecked=false;ready=true;SetFooter("G-code saved. Copy it to your storage card, or open Printer & monitor for USB printing.");Log("Saved G-code: "+result.GcodePath);}
            catch(OperationCanceledException){SetFooter("Slicing cancelled.");Log("Slicing cancelled by user.");}
            catch(Exception ex){Fail(ex);}
            finally{slicing=false;sliceCancellation.Dispose();sliceCancellation=null;cancelSlice.Visibility=Visibility.Collapsed;sliceProgress.Visibility=Visibility.Collapsed;sliceButton.IsEnabled=model!=null&&model.Fits;galleryList.IsEnabled=true;UpdatePrinterState();}
            if(quick&&ready)
            {
                ShowPage(1);
                if(startButton.IsEnabled&&String.Equals(gcodePath,output,StringComparison.OrdinalIgnoreCase))
                    startButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                else SetFooter("Slice saved. Connect an idle printer to start the selected job.");
            }
        }
        private void OpenGcode(){var d=new OpenFileDialog{Filter="Printer G-code (*.gcode;*.gco)|*.gcode;*.gco",Title="Open G-code prepared for the Ender-3 V3 SE"};if(d.ShowDialog(this)==true){SetJob(d.FileName,"Imported G-code · confirm this was sliced for the stock Ender-3 V3 SE.");Log("Selected existing G-code: "+d.FileName);}}
        private async void SetJob(string path,string summary){gcodePath=System.IO.Path.GetFullPath(path);slicedProfileKey=null;jobName.Text=System.IO.Path.GetFileName(gcodePath);jobDetails.Text=summary;toolpathButton.IsEnabled=false;selectedToolpathLoad=null;toolpath=null;UpdatePrinterState();string current=gcodePath;Task timing=ReadJobTimingAsync(current);try{var file=new FileInfo(current);selectedToolpathLength=file.Length;selectedToolpathWriteTime=file.LastWriteTimeUtc;var load=Task.Run(()=>GcodePreview.Load(current));selectedToolpathLoad=load;var parsed=await load;if(selectedToolpathLoad!=load||current!=gcodePath)return;toolpath=parsed;layerSlider.Maximum=Math.Max(0,parsed.Layers.Count-1);layerSlider.Value=0;toolpathButton.IsEnabled=parsed.Layers.Count>0;Log("Layer preview ready · "+parsed.Layers.Count+" layers");if(toolpathMode)RenderToolpath();}catch(Exception ex){Log("Layer preview unavailable: "+ex.Message);}await timing;}
        private void RenderModel()
        {
            toolpathMode=false;layerControls.Visibility=Visibility.Collapsed;toolpathButton.Content="Layer preview";if(model==null){previewModel.Content=null;emptyPreview.Visibility=Visibility.Visible;return;}var loaded=model;dimensions.Text=loaded.Dimensions+"  ·  "+(loaded.Vertices.Count/3).ToString("N0")+" triangles";
            fitText.Text=loaded.Fits?"Fits your bed · centered and placed flat · drag to orbit, scroll to zoom, or reset the view":"Model exceeds the 220 × 220 × 250 mm build volume. Resize it before slicing.";fitText.Foreground=loaded.Fits?Muted:ColorBrush("#FF9C92");
            var mesh=new MeshGeometry3D();double cx=(loaded.Minimum.X+loaded.Maximum.X)/2,cy=(loaded.Minimum.Y+loaded.Maximum.Y)/2;int stride=Math.Max(1,(int)Math.Ceiling(loaded.Vertices.Count/(Program.SafeMode?90000.0:300000.0)));
            for(int i=0;i<loaded.Vertices.Count;i+=3*stride)
            {
                var v0=loaded.Vertices[i];var v1=loaded.Vertices[i+1];var v2=loaded.Vertices[i+2];
                var p0=new Point3D(110+v0.X-cx,v0.Z-loaded.Minimum.Z,-110-(v0.Y-cy));
                var p1=new Point3D(110+v1.X-cx,v1.Z-loaded.Minimum.Z,-110-(v1.Y-cy));
                var p2=new Point3D(110+v2.X-cx,v2.Z-loaded.Minimum.Z,-110-(v2.Y-cy));
                var normal=Vector3D.CrossProduct(p1-p0,p2-p0);
                if(normal.LengthSquared<1e-12)normal=new Vector3D(0,1,0);else normal.Normalize();
                foreach(var point in new[]{p0,p1,p2}){mesh.TriangleIndices.Add(mesh.Positions.Count);mesh.Positions.Add(point);mesh.Normals.Add(normal);}
            }
            mesh.Freeze();var materials=new MaterialGroup();materials.Children.Add(new DiffuseMaterial(ColorBrush("#6FB7D9")));materials.Children.Add(new SpecularMaterial(ColorBrush("#D9F4FF"),24));materials.Freeze();var geo=new GeometryModel3D(mesh,materials){BackMaterial=materials};geo.Freeze();previewModel.Content=geo;emptyPreview.Visibility=Visibility.Collapsed;
        }
        private async Task ApplyTransformAsync()
        {
            if(originalModel==null)return;if(slicing||loading)throw new InvalidOperationException("Wait for the current import or slice to finish.");
            double scale=ReadDouble(scaleInput.Text,.1,1000,"Size")/100,rx=ReadDouble(rotationX.Text,-360,360,"X rotation"),ry=ReadDouble(rotationY.Text,-360,360,"Y rotation"),rz=ReadDouble(rotationZ.Text,-360,360,"Z rotation");
            loading=true;sliceButton.IsEnabled=false;try{if(scale==1&&rx==0&&ry==0&&rz==0)model=originalModel;else{string destination=System.IO.Path.Combine(Program.DataFolder,preparedName);model=await Task.Run(()=>originalModel.TransformAndSave(scale,rx,ry,rz,destination));}RenderModel();}finally{loading=false;sliceButton.IsEnabled=model!=null&&model.Fits&&!slicing;UpdatePrinterState();}
        }
        private void RenderToolpath()
        {
            if(toolpath==null||toolpath.Layers.Count==0)return;int index=Math.Max(0,Math.Min(toolpath.Layers.Count-1,(int)layerSlider.Value));var mesh=toolpath.BuildLayerMesh(index);mesh.Freeze();var mat=new DiffuseMaterial(ColorBrush("#65DCC3"));mat.Freeze();var geo=new GeometryModel3D(mesh,mat){BackMaterial=mat};geo.Freeze();previewModel.Content=geo;emptyPreview.Visibility=Visibility.Collapsed;layerControls.Visibility=Visibility.Visible;toolpathButton.Content="Model preview";layerCaption.Text=String.Format(CultureInfo.InvariantCulture,"Height {0} of {1} · Z {2:0.00} mm · {3}",index+1,toolpath.Layers.Count,toolpath.Layers[index].Z,System.IO.Path.GetFileName(gcodePath));
        }
        private void ShowJobFolder(){if(gcodePath==null){Process.Start("explorer.exe",Quote(Program.DataFolder));return;}Process.Start("explorer.exe","/select,"+Quote(gcodePath));}
        private static string Quote(string path){return "\""+path.Replace("\"","")+"\"";}
        private string chosenPort;
        private bool updatingPort;
        private void RefreshPorts(){
            try{
                var found=SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p=>p).ToArray();
                updatingPort=true;
                ports.ItemsSource=found;
                ports.SelectedItem=found.FirstOrDefault(p=>String.Equals(p,chosenPort,StringComparison.OrdinalIgnoreCase));
                if(!printer.Connected&&!printer.Connecting)printerState.Text=found.Length==0?"No serial ports. Check the USB data cable.":ports.SelectedItem==null?"Choose the printer port in Connection settings.":"Ready to connect.";
            }catch(Exception ex){printerState.Text="Port scan failed. "+ex.Message;}
            finally{updatingPort=false;}
        }
        private void StartAutoConnectWatcher(){autoConnectTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};autoConnectTimer.Tick+=delegate{TryAutoConnectPrinter();};autoConnectTimer.Start();TryAutoConnectPrinter();}
        private void TryAutoConnectPrinter()
        {
            if(autoConnectToggle==null||autoConnectToggle.IsChecked!=true||printer.Connected||printer.Connecting)return;
            if((DateTime.UtcNow-lastAutoConnectAttemptUtc).TotalSeconds<15)return;
            RefreshPorts();
            string port=ports.SelectedItem as string;
            if(port==null||!String.Equals(port,chosenPort,StringComparison.OrdinalIgnoreCase))return;
            lastAutoConnectAttemptUtc=DateTime.UtcNow;
            try{printer.Connect(port,Int32.Parse(baud.SelectedItem as string,CultureInfo.InvariantCulture));printerState.Text="Checking printer on "+port+"…";}
            catch(Exception ex){printerState.Text="Auto-connect failed. Retrying shortly.";Log("Automatic USB connection to "+port+" failed: "+ex.Message);}
        }
        private void Connect(){string port=ports.SelectedItem as string;if(String.IsNullOrEmpty(port))throw new InvalidOperationException("No serial port is selected. Connect the idle printer with a USB data cable, then refresh ports.");printer.Connect(port,Int32.Parse(baud.SelectedItem as string,CultureInfo.InvariantCulture));}
        private void UpdatePrinterState()
        {
            if(connectButton==null)return;bool connected=printer.Connected,busy=printer.Busy;connectionText.Text=connected?"●  Printer connected":printer.Connecting?"●  Checking printer…":"●  Printer offline";connectionText.Foreground=connected?ColorBrush("#65DCC3"):Muted;printerState.Text=printer.Status;
            connectButton.IsEnabled=!connected&&!printer.Connecting;disconnectButton.IsEnabled=connected&&(printer.CardPrinting||!busy);ports.IsEnabled=!connected&&!printer.Connecting;baud.IsEnabled=ports.IsEnabled;
            homeButton.IsEnabled=connected&&!busy;heatButton.IsEnabled=connected&&!busy;coolButton.IsEnabled=connected&&!busy;stopButton.IsEnabled=connected||printer.Connecting;
            startButton.IsEnabled=connected&&!busy&&gcodePath!=null&&!slicing;pauseButton.IsEnabled=printer.Printing&&!printer.Paused;resumeButton.IsEnabled=printer.Paused&&!printer.ClogRecoveryMoving;resumeButton.Content=printer.ClogRecoveryLifted?"Return & resume":printer.ClogRecoveryMoving?"Recovery moving…":"Resume";cancelPrintButton.IsEnabled=(printer.Printing||printer.Paused)&&!printer.ClogRecoveryMoving;clogRecoveryButton.IsEnabled=printer.Printing&&!printer.Paused;clogLiftInput.IsEnabled=!printer.ClogRecoveryActive;
            if(!connected){orbitTemperatureUtc=DateTime.MinValue;emberEvents.ResetTemperature();nozzleReading.Text="— °C";bedReading.Text="— °C";temperatureCaption.Text="Waiting for real temperature readings";}
            if(printer.Status.IndexOf("fault",StringComparison.OrdinalIgnoreCase)>=0||printer.Status.IndexOf("failed",StringComparison.OrdinalIgnoreCase)>=0){connectionText.Foreground=ColorBrush("#FF9C92");SetFooter(printer.Status);}
            fullSlicer.IsEnabled=!loading&&!slicing&&model!=null&&slicer.EnginePath!=null;galleryPrint.IsEnabled=connected&&!busy&&!loading&&!slicing&&model!=null&&model.Fits;galleryPrint.ToolTip=connected?"Slice with the current settings and confirm the USB print.":"Connect the printer over USB to print.";UpdateOffsetControls();if(printUiTimer!=null)RenderPrintProgress();
        }
        private void UpdateSleepPrevention(){PrintJobSnapshot job=printer.CurrentJob;bool shouldHold=job!=null&&job.Source==PrintJobSource.Usb&&(printer.Printing||printer.Paused);if(shouldHold==sleepPreventionActive)return;sleepPreventionActive=shouldHold;try{SetThreadExecutionState(ExecutionStateContinuous|(shouldHold?ExecutionStateSystemRequired:0));}catch{}if(shouldHold)RecordPrintEvent("Sleep prevention active","Windows will stay awake while this USB print is running.");else RecordPrintEvent("Sleep prevention released","Normal Windows power settings are restored.");}
        private bool Confirm(string title,string message){return MessageBox.Show(this,message,title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;}
        private void UI(Action action){if(Dispatcher.HasShutdownStarted)return;if(Dispatcher.CheckAccess())action();else Dispatcher.BeginInvoke(action);}
        private void SetFooter(string text){footerText.Text=text;}
        private void Log(string text){ObservePrintLog(text);string s="["+DateTime.Now.ToString("HH:mm:ss")+"] "+text+Environment.NewLine;if(console.Text.Length>48000)console.Text=console.Text.Substring(console.Text.Length-24000);console.AppendText(s);if(activePage==4)console.ScrollToEnd();try{File.AppendAllText(System.IO.Path.Combine(Program.DataFolder,"activity.log"),s);}catch(IOException){}catch(UnauthorizedAccessException){} }
        private void Fail(Exception ex){Log("ERROR: "+ex.Message);SetFooter(ex.Message);MessageBox.Show(this,ex.Message,"Cosmic Orbit",MessageBoxButton.OK,MessageBoxImage.Warning);}
        private static int ReadInt(string text,int min,int max,string label){int value;if(!Int32.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out value)||value<min||value>max)throw new ArgumentException(label+" must be between "+min+" and "+max+".");return value;}
        private static double ReadDouble(string text,double min,double max,string label){double value;if(!Double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)||Double.IsNaN(value)||Double.IsInfinity(value)||value<min||value>max)throw new ArgumentException(label+" must be between "+min.ToString(CultureInfo.InvariantCulture)+" and "+max.ToString(CultureInfo.InvariantCulture)+".");return value;}
        private static bool Finite(double value){return !Double.IsNaN(value)&&!Double.IsInfinity(value);}
        private static string Reading(double value){return Finite(value)?value.ToString("0",CultureInfo.InvariantCulture):"—";}
        public void WriteSmokeReport(string path){File.WriteAllText(path,new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new{app_version=typeof(AppWindow).Assembly.GetName().Version.ToString(3),selected_port=ports.SelectedItem as string,port_options=ports.ItemsSource,automatic_timelapse_enabled=automaticTimelapse!=null&&automaticTimelapse.IsChecked==true,automatic_timelapse_recording=automaticTimelapseRecording,low_light_assist_enabled=lowLightAssistEnabled,low_light_boost_active=lowLightBoostActive,ai_monitoring=vision.Running,ai_enabled=visionEnabled.IsChecked==true,automatic_pause=visionAutoPause.IsChecked==true,job_progress=progressPercent.Text,native_window=true,printer_connected=printer.Connected,model_loaded=model!=null,toolpath_heights=toolpath==null?0:toolpath.Layers.Count,slice_enabled=sliceButton.IsEnabled,print_enabled=startButton.IsEnabled,heat_enabled=heatButton.IsEnabled,home_enabled=homeButton.IsEnabled,camera_running=webcam.Running,timelapse_recording=timelapse.Recording,camera_start_enabled=cameraStart.IsEnabled,timelapse_start_enabled=recordStart.IsEnabled,flip_controls_enabled=flipHorizontal.IsEnabled}));}
        internal void SelectSmokePage(int page){ShowPage(page);}
        internal void LoadSmokeJob(string path,bool layers){toolpathMode=layers;SetJob(path,"Locally generated G-code · not sent to a printer");}
    }

    public sealed class TemperaturePlot : FrameworkElement
    {
        private readonly List<Point> readings=new List<Point>();
        public void Add(double nozzle,double bed){var last=readings.Count>0?readings[readings.Count-1]:new Point(0,0);if(Double.IsNaN(nozzle)||Double.IsInfinity(nozzle))nozzle=last.X;if(Double.IsNaN(bed)||Double.IsInfinity(bed))bed=last.Y;readings.Add(new Point(nozzle,bed));if(readings.Count>120)readings.RemoveAt(0);InvalidateVisual();}
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);double width=ActualWidth,height=ActualHeight;var grid=new Pen(AppWindow.ColorBrush("#304165"),1);for(int i=0;i<4;i++){double y=12+i*(height-24)/3;dc.DrawLine(grid,new Point(0,y),new Point(width,y));}
            var brush=AppWindow.ColorBrush("#AAB8C9");var label=new FormattedText(readings.Count==0?"Temperature history will appear here":"NOZZLE  /  BED  ·  latest 120 readings",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),11,brush,1.0);dc.DrawText(label,new Point(0,0));
            if(readings.Count<2)return;for(int channel=0;channel<2;channel++){var geometry=new StreamGeometry();using(var c=geometry.Open()){for(int i=0;i<readings.Count;i++){double t=channel==0?readings[i].X:readings[i].Y;var p=new Point(i*width/119,height-8-Math.Max(0,Math.Min(280,t))*(height-30)/280);if(i==0)c.BeginFigure(p,false,false);else c.LineTo(p,true,false);}}geometry.Freeze();dc.DrawGeometry(null,new Pen(AppWindow.ColorBrush(channel==0?"#269BE8FF":"#26C2ADFF"),7),geometry);dc.DrawGeometry(null,new Pen(AppWindow.ColorBrush(channel==0?"#9BE8FF":"#C2ADFF"),2),geometry);}
        }
    }
}