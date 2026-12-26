using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PrintDesk
{
    public static class Program
    {
        public static string AppFolder { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static bool SafeMode, SkipUsb;
        private static string dataPath;
        public static string DataFolder { get { return dataPath??Path.Combine(AppFolder,"Data"); } }
        private static string diagnostic;
        internal static void Note(string text){
            try{File.AppendAllText(diagnostic,DateTime.Now.ToString("HH:mm:ss")+"  "+text+Environment.NewLine);}catch{}
        }
        private static void Report(Exception error){
            Note(error.ToString());
            try{System.Windows.Forms.MessageBox.Show(error.GetBaseException().Message+"\r\n\r\nStartup log: "+diagnostic+"\r\nTry Safe Start.cmd in the extracted folder.","Cosmic Orbit • Beta 3");}catch{}
        }
        private static void Configure(string[] args){
            SafeMode=args.Contains("--safe");
            SkipUsb=SafeMode || args.Any(a=>a.EndsWith("-check")||a.EndsWith("-test")||a=="--progress-demo"||a=="--no-usb");
            string local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CosmicMonkeyDesigns","OrbitBeta3");
            try{Directory.CreateDirectory(local);diagnostic=Path.Combine(local,"Startup.txt");File.WriteAllText(diagnostic,"");}
            catch{diagnostic=Path.Combine(Path.GetTempPath(),"OrbitStartup.txt");}
            Note("Orbit Beta 3  "+Environment.OSVersion+"  CLR "+Environment.Version+"  Safe="+SafeMode);
            AppDomain.CurrentDomain.UnhandledException+=delegate(object s,UnhandledExceptionEventArgs e){Note(Convert.ToString(e.ExceptionObject));};
            dataPath=SafeMode?Path.Combine(local,"Recovery",DateTime.UtcNow.Ticks.ToString()):Path.Combine(AppFolder,"Data");
            try{
                Directory.CreateDirectory(dataPath);
                using(var check=new FileStream(Path.Combine(dataPath,Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){}
            }catch(Exception){
                if(SafeMode)throw;
                dataPath=Path.Combine(local,"Data");Directory.CreateDirectory(dataPath);Note("Using per-user storage.");
            }
            Note("Storage ready");
        }
        [STAThread]
        public static int Main(string[] args)
        {
            try{Configure(args);return Run(args);}catch(Exception error){Report(error);return 1;}
        }
        private static int Run(string[] args){
            if(SafeMode)System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
            Note("Starting Windows interface");
            if(args.Contains("--gallery-check"))return GalleryCheck.Run();
            if(args.Contains("--self-test"))return SelfTests.Run(args);
            var app=new Application(); app.ShutdownMode=ShutdownMode.OnMainWindowClose;
            app.DispatcherUnhandledException += delegate(object s,DispatcherUnhandledExceptionEventArgs e)
            { Report(e.Exception);e.Handled=true; };
            Note("Creating main window");
            var window=new AppWindow();
            if(SafeMode)window.Title+="  ·  SAFE START";
            window.ContentRendered+=delegate{Note("Window rendered");};
            if(args.Contains("--camera-integration-check")){window.Loaded+=async delegate{await window.RunCameraIntegrationCheckAsync(GetArgument(args,"--report")??Path.Combine(DataFolder,"camera-check.json"));window.Close();};app.Run(window);return 0;}
            bool smoke=args.Contains("--smoke-test");
            string model=args.FirstOrDefault(p=>AppWindow.IsModel(p));
            string job=GetArgument(args,"--gcode");
            if(model!=null||job!=null)window.Loaded += async delegate { if(model!=null)await window.LoadModelAsync(model);if(job!=null)window.LoadSmokeJob(job,args.Contains("--layers"));if(args.Contains("--progress-demo"))window.LoadProgressSmokeDemo(job); };
            if(smoke)
            {
                window.Loaded+=delegate{
                    var timer=new DispatcherTimer();timer.Interval=TimeSpan.FromSeconds(3);
                    timer.Tick+=delegate{
                        timer.Stop();
                        try {
                            string target=GetArgument(args,"--screenshot") ?? Path.Combine(DataFolder,"app-preview.png");
                            int page;if(Int32.TryParse(GetArgument(args,"--page"),out page)&&page>=0&&page<=4)window.SelectSmokePage(page);
                            window.UpdateLayout(); var surface=window.Content as FrameworkElement;
                            var image=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);
                            image.Render(surface);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(image));
                            using(var stream=File.Create(target))enc.Save(stream);
                            window.WriteSmokeReport(Path.ChangeExtension(target,".json"));
                        } catch(Exception e){File.WriteAllText(Path.Combine(DataFolder,"smoke-error.txt"),e.ToString());}
                        window.Close();
                    };timer.Start();
                };
            }
            app.Run(window);return 0;
        }
        private static string GetArgument(string[] args,string key){int i=Array.IndexOf(args,key);return i>=0&&i+1<args.Length?args[i+1]:null;}
    }
}
