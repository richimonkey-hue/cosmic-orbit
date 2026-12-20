using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private readonly CameraService webcam=new CameraService();
        private readonly TimelapseRecorder timelapse=new TimelapseRecorder();
        private bool cameraScanning, restoring;
        private DateTime nextScan, retryAfter;
        private string preferredId, retryId;
        private int retries;
        private CheckBox reconnect;
        private ComboBox captureMode;
        private ComboBox cameraDevices,captureInterval,playbackRate;
        private Button cameraStart,cameraStop,cameraSnapshot,recordStart,recordStop,playVideo;
        private Button flipHorizontal,flipVertical,rotateCamera,resetCameraOrientation;
        private Image cameraImage;
        private Border cameraPlaceholder;
        private TextBlock cameraStatus,recordingStatus,recordingDetail,compressionHint;
        private TextBlock orientationCaption;
        private Border cameraBadge;
        private TextBlock cameraBadgeText;
        private DispatcherTimer cameraUiTimer;
        private volatile CameraFrame latestCameraFrame;
        private volatile CameraFrame latestRawCameraFrame;
        private int cameraOrientation;
        private bool cameraOrientationPreferenceUnavailable;
        private readonly object cameraFrameGate=new object();
        private volatile bool showCameraFrames; private int previewQueued;
        private long lastCameraTick;
        private int cameraFramesReceived;
        private bool cameraStarting,cameraStopping,recordingStopping,cameraClosePending,cameraCloseComplete;
        private Task recordingFinalizeTask;
        private TaskCompletionSource<bool> cameraStopCompletion;
        private string lastSavedVideo,recordingFailure;
        private CheckBox automaticTimelapse,lowLightAssist;
        private volatile bool lowLightAssistEnabled=true;
        private volatile bool automaticTimelapsePending;private bool automaticTimelapseStarting,automaticTimelapseRecording,automaticCameraOpened;
        private DateTime automaticRetryUtc;
        private string automaticTimelapseSession,automaticTimelapseFailedSession,automaticTimelapseSkippedSession,automaticTimelapseJobName;
        private double lowLightGamma=1.0;
        private volatile bool lowLightBoostActive;

        private Grid CameraPage()
        {
            var page=new Grid();page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});page.RowDefinitions.Add(new RowDefinition());
            page.Children.Add(Stack(Text("Keep an eye on every layer.",30),Gap(6),Text("Watch your webcam and turn a long print into a short timelapse.",14,Muted),Gap(20)));
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(20)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(300)});Grid.SetRow(body,1);page.Children.Add(body);
            var left=new Grid();left.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});left.RowDefinitions.Add(new RowDefinition());left.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var select=new Grid{Margin=new Thickness(0,0,0,12)};select.ColumnDefinitions.Add(new ColumnDefinition());select.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            cameraDevices=new ComboBox{MinWidth=150};cameraDevices.SelectionChanged+=delegate{
                UpdateCameraControls();
                var chosen=cameraDevices.SelectedItem as CameraDevice;
                if(chosen!=null&&!restoring){retryId=null;retries=0;preferredId=chosen.Id;try{File.WriteAllText(Path.Combine(Program.DataFolder,"camera-device.txt"),chosen.Id);}catch(Exception ex){Log(ex.Message);}automaticTimelapseFailedSession=null;CheckAutomaticTimelapse();}
            };select.Children.Add(cameraDevices);var refresh=Button("Refresh",RefreshCameras);refresh.Margin=new Thickness(8,0,0,0);Grid.SetColumn(refresh,1);select.Children.Add(refresh);left.Children.Add(select);
            var preview=new Grid{Background=ColorBrush("#080D14"),ClipToBounds=true};cameraImage=new Image{Stretch=Stretch.Uniform};preview.Children.Add(cameraImage);
            cameraPlaceholder=new Border{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Child=Stack(new TextBlock{Text="◉",FontSize=44,Foreground=Muted,HorizontalAlignment=HorizontalAlignment.Center},Gap(12),new TextBlock{Text="Camera is off",FontSize=20,Foreground=Ink,HorizontalAlignment=HorizontalAlignment.Center},Gap(6),new TextBlock{Text="Choose your webcam, then start preview.",FontSize=12,Foreground=Muted,TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Center})};preview.Children.Add(cameraPlaceholder);
            var frame=Card(preview,new Thickness(0));Grid.SetRow(frame,1);left.Children.Add(frame);
            var cameraFooter=Stack(Gap(12));var actions=new WrapPanel();cameraStart=Button("Start preview",async delegate{await StartCameraAsync();},true);cameraStop=Button("Stop camera",async delegate{retryId=null;retries=0;
                visionAutoSkippedSession=printer.CurrentJob.SessionId;visionAutoStartedCamera=false;visionAutoCameraSession=null;visionAutoOwned=false;
                automaticTimelapseSkippedSession=printer.CurrentJob.SessionId;automaticTimelapseSession=null;automaticTimelapsePending=false;automaticTimelapseRecording=false;automaticTimelapseStarting=false;
                automaticCameraOpened=false;await StopCameraAsync();
            });cameraSnapshot=Button("Save snapshot…",async delegate{await SaveCameraSnapshotAsync();});foreach(var b in new[]{cameraStart,cameraStop,cameraSnapshot}){b.Margin=new Thickness(0,0,8,8);actions.Children.Add(b);}cameraFooter.Children.Add(actions);cameraStatus=Text("Choose a camera, then select Start preview.",12,Muted);cameraFooter.Children.Add(cameraStatus);cameraFooter.Children.Add(Gap(7));cameraFooter.Children.Add(Text("Works with storage-card prints too. A USB printer connection is not required for video.",12,Muted));Grid.SetRow(cameraFooter,2);left.Children.Add(cameraFooter);body.Children.Add(left);
            var orientationButtons=new WrapPanel{Margin=new Thickness(0,10,0,0)};flipHorizontal=Button("Flip left / right",delegate{ChangeCameraOrientation(cameraOrientation^1);});flipVertical=Button("Flip up / down",delegate{ChangeCameraOrientation(cameraOrientation^2);});rotateCamera=Button("Rotate 90°",delegate{ChangeCameraOrientation((cameraOrientation&3)|((((cameraOrientation>>2)+1)%4)<<2));});resetCameraOrientation=Button("Reset",delegate{ChangeCameraOrientation(0);});foreach(var b in new[]{flipHorizontal,flipVertical,rotateCamera,resetCameraOrientation}){b.Margin=new Thickness(0,0,6,6);b.Padding=new Thickness(10,8,10,8);b.FontSize=12;orientationButtons.Children.Add(b);}cameraFooter.Children.Add(orientationButtons);orientationCaption=Text("Orientation: normal · applies to snapshots and video",11,Muted);cameraFooter.Children.Add(orientationCaption);
            captureMode=new ComboBox{ItemsSource=new[]{"Balanced · 720p / 30","Economy · 480p / 15","Detail · 1080p / 30","Driver default"},SelectedIndex=1};
            reconnect=new CheckBox{Content="Retry this preview if disconnected",IsChecked=false};
            reconnect.Unchecked+=delegate{retryId=null;UpdateCameraControls();};
            var modeSettings=new Expander{Header="Camera quality and reconnect",Content=Stack(captureMode,Gap(5),Text("Frame rates are targets. Try Driver default if preview fails.",11,Muted),reconnect)};
            var settings=Stack(modeSettings,Gap(12),Text("TIMELAPSE",11,Amber),Gap(14),Text("Capture one frame every",12,Muted),Gap(5));captureInterval=new ComboBox{ItemsSource=new[]{"2 seconds","5 seconds","10 seconds","15 seconds","30 seconds","60 seconds"},SelectedIndex=2};settings.Children.Add(captureInterval);settings.Children.Add(Gap(14));settings.Children.Add(Text("Video playback",12,Muted));settings.Children.Add(Gap(5));playbackRate=new ComboBox{ItemsSource=new[]{"24 frames / second","30 frames / second"},SelectedIndex=0};settings.Children.Add(playbackRate);
            automaticTimelapse=new CheckBox{Content="Automatically start and stop with each print",IsChecked=false,Margin=new Thickness(0,12,0,0)};
            automaticTimelapse.Checked+=delegate{WriteEmberPreference("automatic-timelapse.txt","on");automaticTimelapseSkippedSession=null;automaticTimelapseFailedSession=null;CheckAutomaticTimelapse();};
            automaticTimelapse.Unchecked+=delegate{WriteEmberPreference("automatic-timelapse.txt","off");CheckAutomaticTimelapse();};
            settings.Children.Add(automaticTimelapse);settings.Children.Add(Text("Starts when a USB or SD-card print begins and saves when it ends.",11,Muted));settings.Children.Add(Gap(10));
            lowLightAssist=new CheckBox{Content="Software low-light boost",IsChecked=ReadEmberPreference("camera-low-light.txt","off")=="on",Margin=new Thickness(0,6,0,0)};
            lowLightAssistEnabled=lowLightAssist.IsChecked==true;
            lowLightAssist.Checked+=delegate{lock(cameraFrameGate){lowLightAssistEnabled=true;lowLightGamma=1.0;}WriteEmberPreference("camera-low-light.txt","off");};
            lowLightAssist.Unchecked+=delegate{lock(cameraFrameGate){lowLightAssistEnabled=false;lowLightGamma=1.0;lowLightBoostActive=false;}WriteEmberPreference("camera-low-light.txt","off");};
            settings.Children.Add(lowLightAssist);settings.Children.Add(Text("The webcam uses auto-exposure and gain when supported; the software boost brightens dim frames.",11,Muted));settings.Children.Add(Gap(12));
            settings.Children.Add(Gap(12));compressionHint=Text("",12,Muted);settings.Children.Add(compressionHint);captureInterval.SelectionChanged+=delegate{UpdateCompressionHint();};playbackRate.SelectionChanged+=delegate{UpdateCompressionHint();};settings.Children.Add(Gap(18));
            recordStart=Button("Start timelapse…",StartTimelapse,true);recordStop=Button("Stop & save video",async delegate{automaticTimelapseSkippedSession=printer.CurrentJob.SessionId;automaticTimelapseSession=null;automaticTimelapsePending=false;automaticTimelapseRecording=false;await StopTimelapseAsync();await ReleaseAutomaticCameraIfIdleAsync();});settings.Children.Add(recordStart);settings.Children.Add(Gap(8));settings.Children.Add(recordStop);settings.Children.Add(Gap(16));recordingStatus=Text("Ready when your camera is",15);recordingDetail=Text("",12,Muted);settings.Children.Add(recordingStatus);settings.Children.Add(Gap(5));settings.Children.Add(recordingDetail);settings.Children.Add(Gap(18));playVideo=Button("Play saved video",PlaySavedTimelapse);settings.Children.Add(playVideo);settings.Children.Add(Gap(8));settings.Children.Add(Button("Open video folder",OpenVideoFolder));settings.Children.Add(Gap(18));settings.Children.Add(Text("Videos save locally as AVI. Recording runs only while this app is open and the PC is awake. Timelapse capture does not move or pause the printer.",12,Muted));settings.Children.Add(Gap(16));settings.Children.Add(Button("Windows camera settings",delegate{Process.Start(new ProcessStartInfo("ms-settings:privacy-webcam"){UseShellExecute=true});}));
            var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=Card(settings)};Grid.SetColumn(scroll,2);body.Children.Add(scroll);return page;
        }
        private void InitializeCameraServices()
        {
            // Load before registering frame callbacks so the first preview uses the restored transform.
            try { cameraOrientation = CameraOrientation.LoadPreference(Program.DataFolder); }
            catch (IOException) { cameraOrientationPreferenceUnavailable = true; }
            catch (UnauthorizedAccessException) { cameraOrientationPreferenceUnavailable = true; }
            try{preferredId=File.ReadAllText(Path.Combine(Program.DataFolder,"camera-device.txt"));}catch(FileNotFoundException){}catch(Exception ex){Log(ex.Message);}
            webcam.Frame+=AcceptCameraFrame;
            webcam.Error+=delegate(string message){UI(async delegate{ArmRetry();automaticRetryUtc=DateTime.UtcNow.AddSeconds(10);automaticTimelapseFailedSession=automaticTimelapseSession;automaticTimelapsePending=false;automaticTimelapseRecording=false;automaticCameraOpened=false;Log("Camera: "+message);await StopCameraAsync();cameraStatus.Text="Camera stopped: "+message;SetFooter("Camera stopped. Check the camera connection or Windows camera permissions.");});};
            timelapse.Error+=delegate(string message){UI(async delegate{recordingFailure=message;automaticRetryUtc=DateTime.UtcNow.AddSeconds(10);automaticTimelapseFailedSession=automaticTimelapseSession;automaticTimelapsePending=false;automaticTimelapseRecording=false;Log("Timelapse: "+message);await StopTimelapseAsync();recordingStatus.Text="Recording stopped";recordingDetail.Text=message;await ReleaseAutomaticCameraIfIdleAsync();});};
            cameraUiTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};cameraUiTimer.Tick+=delegate{UpdateRecordingReadout();CheckAutomaticTimelapse();if(DateTime.UtcNow>=nextScan&&(activePage==2&&IsActive||retryId!=null||automaticTimelapse.IsChecked==true))Scan(false);if(webcam.Running&&!cameraStarting&&!cameraStopping&&lastCameraTick!=0&&(Stopwatch.GetTimestamp()-Interlocked.Read(ref lastCameraTick))/(double)Stopwatch.Frequency>15){cameraStatus.Text="No camera frames received. Stopping preview…";StopUnresponsiveCamera();}};cameraUiTimer.Start();
            UpdateCompressionHint();UpdateCameraControls();UpdateOrientationReadout();
        }
        private void ArmRetry(){
            if(reconnect.IsChecked!=true||automaticCameraOpened||cameraClosePending||cameraStopping)return;
            var chosen=cameraDevices.SelectedItem as CameraDevice;
            if(chosen==null)return;
            retryId=chosen.Id;retryAfter=DateTime.UtcNow.AddSeconds(7);
        }
        private void RefreshCameras(){Scan(true);}
        private async void Scan(bool force){
            if(cameraScanning||webcam.Running||cameraStarting||cameraStopping||cameraClosePending||cameraCloseComplete||cameraDevices.IsDropDownOpen)return;
            if(DateTime.UtcNow<nextScan&&!force)return;
            cameraScanning=true;nextScan=DateTime.UtcNow.AddSeconds(6);
            try{
                var list=await webcam.ListAsync();
                if(webcam.Running||cameraStarting||cameraStopping||cameraClosePending||cameraCloseComplete||cameraDevices.IsDropDownOpen)return;
                var old=cameraDevices.Items.Cast<CameraDevice>();
                bool changed=!old.Select(d=>d.Id).SequenceEqual(list.Select(d=>d.Id))||!old.Select(d=>d.Name).SequenceEqual(list.Select(d=>d.Name));
                if(cameraHint!=null)cameraHint.Text=webcam.Running?"Preview is on. Open the camera to record or save a snapshot.":list.Count==0?"Plug in a webcam. You can still use the rest of the app.":list.Count==1?"Found "+list[0].Name+". Select it and choose Start preview.":list.Count+" cameras found. Choose which one to preview.";
                if(changed||force){
                    restoring=true;
                    try{cameraDevices.ItemsSource=list;cameraDevices.SelectedIndex=CameraChoice.Find(list.Select(d=>d.Id).ToArray(),preferredId);}
                    finally{restoring=false;}
                    cameraStatus.Text=list.Count==0?"No Windows webcam detected. Check USB and camera privacy settings.":
                       cameraDevices.SelectedIndex>=0?"Ready · start preview to check the view":String.IsNullOrEmpty(preferredId)?"Select a camera to use for preview.":"Saved camera missing. Reconnect it or choose another camera.";
                    UpdateCameraControls();
                }
                var selected=cameraDevices.SelectedItem as CameraDevice;
                if(selected==null)return;
                if(CameraChoice.Retry(retryId,selected.Id,reconnect.IsChecked==true,retries)&&DateTime.UtcNow>=retryAfter){
                    retries++;retryAfter=DateTime.UtcNow.AddSeconds(12);
                    await StartCameraAsync(true,"preview");
                    if(webcam.Running){automaticCameraOpened=false;retryId=null;}
                    else if(retries>=3){retryId=null;cameraStatus.Text="Preview retries paused. Check USB and permissions, then start preview.";}
                    UpdateCameraControls();
                }else if(changed&&retryId==null){CheckAutomaticTimelapse();}
            }catch(Exception ex){if(!cameraClosePending)cameraStatus.Text="Camera scan failed. "+ex.Message;}
            finally{cameraScanning=false;}
        }
        private async Task StartCameraAsync(bool automatic = false, string automaticReason = null)
        {
            var selected=cameraDevices.SelectedItem as CameraDevice;
            if(selected==null){var error=new InvalidOperationException("Choose a webcam first. Connect it and choose Refresh if the list is empty.");if(automatic)ReportAutomaticCameraFailure(error,automaticReason);else Fail(error);return;}
            if(cameraStarting||cameraStopping||webcam.Running||cameraClosePending)return;
            selected.Mode=captureMode.SelectedIndex;
            if(!automatic){retryId=null;retries=0;}
            bool wasRunning=webcam.Running;cameraStarting=true;cameraStatus.Text="Starting "+selected.Name+"…";Interlocked.Exchange(ref lastCameraTick,Stopwatch.GetTimestamp());UpdateCameraControls();
            try{await webcam.StartAsync(selected);if(automatic&&automaticReason!="preview"&&!wasRunning&&webcam.Running)automaticCameraOpened=true;Interlocked.Exchange(ref lastCameraTick,Stopwatch.GetTimestamp());if(!cameraStopping&&!cameraClosePending)cameraStatus.Text=latestCameraFrame==null?"Waiting for the first frame from "+selected.Name+"…":"Live preview · camera on";Log("Camera preview started: "+selected.Name);}
            catch(Exception ex){cameraStatus.Text="Camera could not start. Check Windows permissions and whether another app is using it.";if(automatic)ReportAutomaticCameraFailure(ex,automaticReason);else Fail(ex);}
            finally{cameraStarting=false;UpdateCameraControls();}
        }
        private void ReportAutomaticCameraFailure(Exception error,string reason)
        {
            string detail=error==null?"The camera could not start.":error.Message;
            if(reason=="timelapse"){recordingStatus.Text="Automatic timelapse will retry in 10 seconds";recordingDetail.Text=detail;Log("Automatic timelapse camera: "+detail);}
            else if(reason=="preview"){cameraStatus.Text="Preview retry failed. "+detail;}
            else{if(visionAction!=null)visionAction.Text="Jet could not start the camera: "+detail;Log("Automatic camera: "+detail);}
        }
        private void AcceptCameraFrame(CameraFrame frame)
        {
            Interlocked.Increment(ref cameraFramesReceived);
            lock(cameraFrameGate){latestRawCameraFrame=frame;frame=EnhanceLowLight(OrientCameraFrame(frame));latestCameraFrame=frame;try{timelapse.OfferFrame(frame);vision.OfferFrame(frame);}catch(Exception ex){UI(delegate{Log("Camera frame processing: "+ex.Message);});}}
            Interlocked.Exchange(ref lastCameraTick,Stopwatch.GetTimestamp());
            QueueCameraPreview();if(automaticTimelapsePending)UI(delegate{TryStartAutomaticTimelapse();});
        }
        private void QueueCameraPreview()
        {
            if(!showCameraFrames||Interlocked.Exchange(ref previewQueued,1)!=0)return;
            UI(delegate{
                try{var latest=latestCameraFrame;if(latest==null)return;if(activePage!=2||WindowState==WindowState.Minimized)return;
                    var bitmap=cameraImage.Source as WriteableBitmap;
                    if(bitmap==null||bitmap.PixelWidth!=latest.Width||bitmap.PixelHeight!=latest.Height){
                        bitmap=new WriteableBitmap(latest.Width,latest.Height,96,96,PixelFormats.Bgr24,null);cameraImage.Source=bitmap;
                    }
                    bitmap.WritePixels(new Int32Rect(0,0,latest.Width,latest.Height),latest.Pixels,latest.Stride,0);cameraPlaceholder.Visibility=Visibility.Collapsed;cameraStatus.Text=String.Format(CultureInfo.InvariantCulture,"Live preview · {0} × {1} · camera on{2}",latest.Width,latest.Height,lowLightBoostActive?" · low-light assist":"");UpdateCameraControls();}
                catch(Exception ex){cameraStatus.Text="Preview error: "+ex.Message;}
                finally{Interlocked.Exchange(ref previewQueued,0);}
            });
        }
        private async void StopUnresponsiveCamera(){ArmRetry();await StopCameraAsync();cameraStatus.Text="Camera stopped because no frames arrived. Check its cable, permissions, or another camera app.";}
        private async Task StopCameraAsync()
        {
            if(cameraStopping){if(cameraStopCompletion!=null)await cameraStopCompletion.Task;return;}cameraStopping=true;cameraStopCompletion=new TaskCompletionSource<bool>();UpdateCameraControls();
            try{await StopVisionAsync();await StopTimelapseAsync();await webcam.StopAsync();latestRawCameraFrame=latestCameraFrame=null;cameraImage.Source=null;cameraPlaceholder.Visibility=Visibility.Visible;Interlocked.Exchange(ref lastCameraTick,0);cameraStatus.Text="Camera off";if(cameraHint!=null)cameraHint.Text="Camera is off. Open camera setup to preview.";}
            catch(Exception ex){cameraStatus.Text="Camera shutdown: "+ex.Message;Log(cameraStatus.Text);}
            finally{cameraStopping=false;cameraStopCompletion.TrySetResult(true);UpdateCameraControls();}
        }
        private static string DefaultTimelapseFolder{get{return Path.Combine(Program.DataFolder,"Timelapses");}}
        private void StartTimelapse()
        {
            if(!webcam.Running||latestCameraFrame==null)throw new InvalidOperationException("Start the webcam preview and wait for an image before recording.");
            Directory.CreateDirectory(DefaultTimelapseFolder);var dialog=new SaveFileDialog{Filter="Timelapse video (*.avi)|*.avi",FileName="CosmicOrbit_"+DateTime.Now.ToString("yyyy-MM-dd_HHmmss",CultureInfo.InvariantCulture)+".avi",InitialDirectory=DefaultTimelapseFolder,Title="Save timelapse video"};if(dialog.ShowDialog(this)!=true)return;
            if(!webcam.Running||latestCameraFrame==null)throw new InvalidOperationException("The camera stopped while the save dialog was open. Start preview again before recording.");
            BeginRecording(dialog.FileName);
        }
        private void BeginRecording(string path,bool automatic=false)
        {
            recordingFailure=null;lastSavedVideo=null;lock(cameraFrameGate){timelapse.Start(path,SelectedInterval(),SelectedPlaybackRate());timelapse.OfferFrame(latestCameraFrame);}automaticTimelapseRecording=automatic;recordingStatus.Text=automatic?"● Auto timelapse recording":"● Recording";recordingStatus.Foreground=ColorBrush("#65DCC3");recordingDetail.Text=automatic?"This video is linked to the current print.":"";Log((automatic?"Automatic timelapse started":"Timelapse started")+" · one frame every "+SelectedInterval()+" seconds · "+path);UpdateCameraControls();
        }
        private async Task StopTimelapseAsync()
        {
            if(recordingStopping){if(recordingFinalizeTask!=null){try{await recordingFinalizeTask;}catch(Exception ex){Log("Timelapse finishing: "+ex.Message);}}return;}
            bool active=timelapse.Recording;if(!active&&!timelapse.Finalizing&&timelapse.FrameCount==0)return;
            recordingStopping=true;UpdateCameraControls();string output=timelapse.OutputPath;
            try{if(active||timelapse.Finalizing)recordingStatus.Text="Finishing video…";recordingFinalizeTask=Task.Run(delegate{timelapse.Stop();});await recordingFinalizeTask;if(timelapse.FrameCount>0&&!String.IsNullOrEmpty(output)&&File.Exists(output)&&recordingFailure==null){lastSavedVideo=output;recordingStatus.Text="Video saved";recordingStatus.Foreground=Ink;recordingDetail.Text=timelapse.FrameCount+" frames · "+Path.GetFileName(output);Log("Timelapse saved: "+output);}else if(recordingFailure!=null){recordingStatus.Text="Recording stopped";recordingDetail.Text=recordingFailure;}else if(active){recordingStatus.Text="No frames were recorded";recordingDetail.Text="Start preview, then try recording again.";}}
            catch(Exception ex){recordingFailure=ex.Message;recordingStatus.Text="Video could not finish";recordingDetail.Text=ex.Message;Log("Timelapse finalization: "+ex.Message);}
            finally{recordingStopping=false;recordingFinalizeTask=null;automaticTimelapseRecording=false;UpdateCameraControls();}
        }
        private async Task SaveCameraSnapshotAsync()
        {
            CameraFrame frame=latestCameraFrame;if(frame==null)throw new InvalidOperationException("Start camera preview before taking a snapshot.");Directory.CreateDirectory(DefaultTimelapseFolder);
            var dialog=new SaveFileDialog{Filter="JPEG image (*.jpg)|*.jpg",FileName="CosmicOrbit_snapshot_"+DateTime.Now.ToString("yyyyMMdd_HHmmss",CultureInfo.InvariantCulture)+".jpg",InitialDirectory=DefaultTimelapseFolder,Title="Save camera snapshot"};if(dialog.ShowDialog(this)!=true)return;
            await Task.Run(delegate{var bitmap=BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Bgr24,null,frame.Pixels,frame.Stride);bitmap.Freeze();var encoder=new JpegBitmapEncoder{QualityLevel=90};encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(dialog.FileName))encoder.Save(file);});SetFooter("Snapshot saved: "+Path.GetFileName(dialog.FileName));Log("Camera snapshot saved: "+dialog.FileName);
        }
        private int SelectedInterval(){return new[]{2,5,10,15,30,60}[Math.Max(0,captureInterval.SelectedIndex)];}
        private int SelectedPlaybackRate(){return playbackRate.SelectedIndex==1?30:24;}
        private void UpdateCompressionHint(){if(compressionHint==null||captureInterval==null||playbackRate==null)return;double seconds=3600.0/SelectedInterval()/SelectedPlaybackRate();compressionHint.Text=String.Format(CultureInfo.InvariantCulture,"One hour of printing becomes about {0:0.#} seconds of video.",seconds);}
        private void UpdateCameraControls()
        {
            if(cameraStart==null)return;if(cameraHint!=null&&webcam.Running)cameraHint.Text="Preview is on. Open the camera to record or save a snapshot.";captureMode.IsEnabled=!webcam.Running&&!cameraStarting&&!cameraStopping;bool running=webcam.Running,recording=timelapse.Recording,finalizing=timelapse.Finalizing;cameraDevices.IsEnabled=!running&&!cameraStarting&&!cameraStopping;cameraStart.IsEnabled=!running&&!cameraStarting&&!cameraStopping&&cameraDevices.SelectedItem!=null;cameraStop.IsEnabled=(retryId!=null||running||cameraStarting)&&!cameraStopping;cameraSnapshot.IsEnabled=running&&latestCameraFrame!=null&&!cameraStopping;recordStart.IsEnabled=running&&latestCameraFrame!=null&&!cameraStarting&&!recording&&!finalizing&&!recordingStopping&&!cameraStopping;recordStop.IsEnabled=(recording||finalizing)&&!recordingStopping;captureInterval.IsEnabled=playbackRate.IsEnabled=!recording&&!finalizing&&!recordingStopping;playVideo.IsEnabled=lastSavedVideo!=null&&File.Exists(lastSavedVideo);if(flipHorizontal!=null)foreach(var b in new[]{flipHorizontal,flipVertical,rotateCamera,resetCameraOrientation})b.IsEnabled=!recording&&!finalizing&&!recordingStopping&&!cameraStopping;
            if(cameraBadge!=null){cameraBadge.Visibility=running||cameraStarting||finalizing?Visibility.Visible:Visibility.Collapsed;cameraBadgeText.Text=recording?"●  Timelapse recording":finalizing?"●  Saving video":cameraStarting?"●  Starting camera…":"●  Camera on";cameraBadgeText.Foreground=recording?ColorBrush("#65DCC3"):Amber;}
        }
        private void UpdateRecordingReadout()
        {
            if(!timelapse.Recording)return;recordingStatus.Text="● Recording";recordingStatus.Foreground=ColorBrush("#65DCC3");TimeSpan elapsed=timelapse.Elapsed;recordingDetail.Text=String.Format(CultureInfo.InvariantCulture,"{0} frames · {1:00}:{2:00}:{3:00} elapsed\nAbout {4:0.0}s of video",timelapse.FrameCount,(int)elapsed.TotalHours,elapsed.Minutes,elapsed.Seconds,timelapse.FrameCount/(double)SelectedPlaybackRate());
        }
        private void PlaySavedTimelapse(){if(lastSavedVideo==null||!File.Exists(lastSavedVideo))throw new FileNotFoundException("Record and save a timelapse first.");Process.Start(new ProcessStartInfo(lastSavedVideo){UseShellExecute=true});}
        private void OpenVideoFolder(){string output=lastSavedVideo??timelapse.OutputPath;string folder=output==null?DefaultTimelapseFolder:Path.GetDirectoryName(output);Directory.CreateDirectory(folder);Process.Start("explorer.exe",Quote(folder));}
        private CameraFrame OrientCameraFrame(CameraFrame frame){int bits=Volatile.Read(ref cameraOrientation);return CameraOrientation.Apply(frame,(bits&1)!=0,(bits&2)!=0,bits>>2);}
        private CameraFrame EnhanceLowLight(CameraFrame frame)
        {
            if(frame==null)return null;
            if(!lowLightAssistEnabled){lowLightGamma=1.0;lowLightBoostActive=false;return frame;}
            long total=0;int samples=0;
            for(int y=0;y<frame.Height;y+=16)for(int x=0;x<frame.Width;x+=16)
            {
                int p=y*frame.Stride+x*3;
                int luminance=(frame.Pixels[p+2]*299+frame.Pixels[p+1]*587+frame.Pixels[p]*114)/1000;
                total+=luminance;samples++;
            }
            double average=samples==0?128:total/(double)samples;
            double target=1.0;
            if(average<92)
            {
                double normalized=Math.Max(1.0,average)/255.0;
                target=Math.Log(88.0/255.0)/Math.Log(normalized);
                target=Math.Max(.58,Math.Min(1.0,target));
            }
            lowLightGamma=lowLightGamma*.82+target*.18;
            lowLightBoostActive=lowLightGamma<.985;
            if(!lowLightBoostActive)return frame;
            var lookup=new byte[256];
            for(int i=0;i<256;i++)lookup[i]=(byte)Math.Max(0,Math.Min(255,Math.Round(255.0*Math.Pow(i/255.0,lowLightGamma))));
            byte[] pixels=new byte[frame.Pixels.Length];
            for(int i=0;i<pixels.Length;i++)pixels[i]=lookup[frame.Pixels[i]];
            return new CameraFrame{Pixels=pixels,Width=frame.Width,Height=frame.Height,Stride=frame.Stride,TimestampUtc=frame.TimestampUtc};
        }
        private void ChangeCameraOrientation(int bits)
        {
            lock(cameraFrameGate){if(timelapse.Recording||timelapse.Finalizing||recordingStopping)throw new InvalidOperationException("Stop and save the timelapse before changing orientation.");Interlocked.Exchange(ref cameraOrientation,bits);vision.ResetEvidence();visionPausePolicy.Enabled=false;if(vision.Running&&visionEnabled.IsChecked==true&&visionAutoPause.IsChecked==true)visionPausePolicy.Enabled=true;var raw=latestRawCameraFrame;if(raw!=null)latestCameraFrame=EnhanceLowLight(OrientCameraFrame(raw));}if(latestCameraFrame!=null)QueueCameraPreview();
            try { CameraOrientation.SavePreference(Program.DataFolder, bits); cameraOrientationPreferenceUnavailable = false; }
            catch (IOException) { cameraOrientationPreferenceUnavailable = true; }
            catch (UnauthorizedAccessException) { cameraOrientationPreferenceUnavailable = true; }
            UpdateOrientationReadout();
        }
        private async void CheckAutomaticTimelapse()
        {
            if(automaticTimelapse==null||Dispatcher.HasShutdownStarted||cameraClosePending||automaticTimelapseStarting)return;
            var job=printer.CurrentJob;
            bool active=printer.Connected&&!String.IsNullOrEmpty(job.SessionId)&&!job.EndConfirmed&&
                (job.Phase==PrintJobPhase.Starting||job.Phase==PrintJobPhase.Printing||job.Phase==PrintJobPhase.Paused||job.Phase==PrintJobPhase.Finishing);
            bool enabled=automaticTimelapse.IsChecked==true;
            if(!enabled||!active)
            {
                if(automaticTimelapseSession!=null)await StopAutomaticTimelapseAsync();
                else await ReleaseAutomaticCameraIfIdleAsync();
                return;
            }
            if(job.SessionId==automaticTimelapseSkippedSession||(job.SessionId==automaticTimelapseFailedSession && DateTime.UtcNow < automaticRetryUtc))return;
            if(automaticTimelapseSession!=job.SessionId)
            {
                if(automaticTimelapseSession!=null)await StopAutomaticTimelapseAsync();
                automaticTimelapseSession=job.SessionId;automaticTimelapseJobName=job.Name;automaticTimelapsePending=true;
            }
            if(timelapse.Recording&&!automaticTimelapseRecording){automaticTimelapsePending=false;return;}
            if(timelapse.Recording||timelapse.Finalizing||recordingStopping||automaticTimelapseStarting)return;
            automaticTimelapsePending=true;
            if(webcam.Running){TryStartAutomaticTimelapse();return;}
            if(cameraStarting||cameraStopping)return;
            if(cameraDevices.SelectedItem==null)
            {
                automaticTimelapseStarting=true;try{Scan(false);}finally{automaticTimelapseStarting=false;}
            }
            if(cameraDevices.SelectedItem==null)
            {
                recordingStatus.Text="Automatic timelapse waiting for a webcam";
                recordingDetail.Text="Connect or select a camera; the detected print is in progress.";
                return;
            }
            automaticTimelapseStarting=true;
            try{await StartCameraAsync(true,"timelapse");}
            finally{automaticTimelapseStarting=false;}
            if(webcam.Running){if(automaticTimelapsePending)TryStartAutomaticTimelapse();else await ReleaseAutomaticCameraIfIdleAsync();}
            else{automaticRetryUtc=DateTime.UtcNow.AddSeconds(10);automaticTimelapseFailedSession=job.SessionId;automaticTimelapsePending=false;}
        }
        private void TryStartAutomaticTimelapse()
        {
            if(!automaticTimelapsePending||automaticTimelapseStarting||automaticTimelapse==null||automaticTimelapse.IsChecked!=true||
                !webcam.Running||latestCameraFrame==null||timelapse.Recording||timelapse.Finalizing||recordingStopping)return;
            var job=printer.CurrentJob;
            if(String.IsNullOrEmpty(automaticTimelapseSession)||job.SessionId!=automaticTimelapseSession||job.EndConfirmed)return;
            string name=String.IsNullOrWhiteSpace(automaticTimelapseJobName)?"Print":automaticTimelapseJobName;
            foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');
            name=name.Trim();if(name.Length>64)name=name.Substring(0,64);if(name.Length==0)name="Print";
            string path=Path.Combine(DefaultTimelapseFolder,"CosmicOrbit_"+name+"_"+DateTime.Now.ToString("yyyy-MM-dd_HHmmss",CultureInfo.InvariantCulture)+".avi");
            try{Directory.CreateDirectory(DefaultTimelapseFolder);BeginRecording(path,true);automaticTimelapsePending=false;}
            catch(Exception ex){automaticRetryUtc=DateTime.UtcNow.AddSeconds(10);automaticTimelapseFailedSession=automaticTimelapseSession;automaticTimelapsePending=false;recordingStatus.Text="Automatic timelapse will retry in 10 seconds";recordingDetail.Text=ex.Message;Log("Automatic timelapse: "+ex.Message);}
        }
        private async Task StopAutomaticTimelapseAsync()
        {
            bool stop=automaticTimelapseRecording;
            automaticTimelapseSession=null;automaticTimelapsePending=false;automaticTimelapseStarting=false;automaticTimelapseJobName=null;
            if(stop&&(timelapse.Recording||timelapse.Finalizing))await StopTimelapseAsync();
            automaticTimelapseRecording=false;
            await ReleaseAutomaticCameraIfIdleAsync();
        }
        private bool AutomaticCameraStillNeeded()
        {
            return automaticTimelapseSession!=null||
                (visionAutoStartedCamera||visionAutoOwned||vision.Running||visionStarting||timelapse.Recording||timelapse.Finalizing||recordingStopping);
        }
        private async Task ReleaseAutomaticCameraIfIdleAsync()
        {
            if(!automaticCameraOpened||AutomaticCameraStillNeeded()||cameraStopping||cameraClosePending)return;
            automaticCameraOpened=false;
            await StopCameraAsync();
        }
        private void UpdateOrientationReadout(){int bits=cameraOrientation;flipHorizontal.Background=(bits&1)!=0?ColorBrush("#3A3327"):ColorBrush("#222D3D");flipVertical.Background=(bits&2)!=0?ColorBrush("#3A3327"):ColorBrush("#222D3D");flipHorizontal.Foreground=(bits&1)!=0?Amber:Ink;flipVertical.Foreground=(bits&2)!=0?Amber:Ink;orientationCaption.Text="Orientation: "+((bits>>2)==0?"normal":((bits>>2)*90)+"° clockwise")+((bits&1)!=0?" · left/right flipped":"")+((bits&2)!=0?" · up/down flipped":"")+" · applies to snapshots and video"+(cameraOrientationPreferenceUnavailable?" · saved preference unavailable":" · remembered between launches");}
        private bool HandleCameraClosing(CancelEventArgs e)
        {
            if(cameraCloseComplete)return true;
            if(webcam.Running||cameraStarting||timelapse.Recording||timelapse.Finalizing||recordingStopping||cameraStopping){e.Cancel=true;if(cameraClosePending)return false;if(timelapse.Recording&&MessageBox.Show(this,"Save the timelapse and close Cosmic Orbit?","Recording in progress",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return false;cameraClosePending=true;FinishCameraClose();return false;}
            if(cameraUiTimer!=null)cameraUiTimer.Stop();webcam.Dispose();timelapse.Dispose();cameraCloseComplete=true;return true;
        }
        private async void FinishCameraClose(){await Task.Yield();await StopCameraAsync();if(timelapse.Finalizing){cameraClosePending=false;MessageBox.Show(this,"The video is still finishing its disk write. Leave the app open, then try closing it again.","Finishing timelapse");return;}if(cameraUiTimer!=null)cameraUiTimer.Stop();webcam.Dispose();timelapse.Dispose();cameraCloseComplete=true;Close();}
        internal async Task RunCameraIntegrationCheckAsync(string report)
        {
            int ticks=0;string error=null;bool started=false;int w=0,h=0;var heartbeat=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};heartbeat.Tick+=delegate{ticks++;};heartbeat.Start();
            try{var devices=await webcam.ListAsync();var hd=devices.FirstOrDefault(d=>d.Id==preferredId);if(hd==null)throw new InvalidOperationException("Select your camera in the app first. No alternative camera was opened.");ShowPage(2);await webcam.StartAsync(hd);started=webcam.Running;await Task.Delay(3000);var f=latestCameraFrame;if(f!=null){w=f.Width;h=f.Height;}}
            catch(Exception ex){error=ex.Message;}
            await StopCameraAsync();heartbeat.Stop();
            File.WriteAllText(report,new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new{started=started,stopped=!webcam.Running,frames=cameraFramesReceived,width=w,height=h,ui_heartbeat_ticks=ticks,printer_connected=printer.Connected,photos_saved=false,videos_saved=false,error=error}));
        }
    }

    // Camera COM calls and its event timer share an STA dispatcher, keeping device
    // negotiation and shutdown off the WPF interface thread. No camera opens here.
    internal sealed class CameraService : IDisposable
    {
        private readonly CameraCapture capture=new CameraCapture();
        private readonly TaskCompletionSource<Dispatcher> ready=new TaskCompletionSource<Dispatcher>();
        private Thread thread;
        private int disposed;
        public event Action<CameraFrame> Frame;
        public event Action<string> Error;
        public bool Running{get{return capture.Running;}}
        public CameraService(){capture.Frame+=delegate(CameraFrame f){var h=Frame;if(h!=null)h(f);};capture.Error+=delegate(string s){var h=Error;if(h!=null)h(s);};}
        private void StartWorker(){if(thread!=null)return;thread=new Thread(delegate(){var dispatcher=Dispatcher.CurrentDispatcher;ready.SetResult(dispatcher);Dispatcher.Run();});thread.Name="Cosmic Orbit camera host";thread.IsBackground=true;thread.SetApartmentState(ApartmentState.STA);thread.Start();}
        private async Task InvokeAsync(Action action){if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException("CameraService");StartWorker();Dispatcher dispatcher=await ready.Task;await dispatcher.InvokeAsync(action).Task;}
        public async Task<List<CameraDevice>> ListAsync(){List<CameraDevice> list=null;await InvokeAsync(delegate{list=CameraCapture.Enumerate();});return list;}
        public Task StartAsync(CameraDevice device){return InvokeAsync(delegate{capture.Start(device);});}
        public Task StopAsync(){return InvokeAsync(delegate{capture.Stop();});}
        public void Dispose(){if(Interlocked.Exchange(ref disposed,1)!=0||thread==null)return;var dispatcher=ready.Task.GetAwaiter().GetResult();dispatcher.BeginInvoke(new Action(delegate{try{capture.Dispose();}finally{Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);}}));if(Thread.CurrentThread!=thread)thread.Join(5000);}
    }
}