using System;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private readonly VisionMonitorService vision=new VisionMonitorService();
        private readonly VisionAutoPausePolicy visionPausePolicy=new VisionAutoPausePolicy();
        private TextBlock visionStatus,visionScore,visionEvidence,visionAction,visionSetupDetail;
        private CheckBox visionEnabled,visionAutoPause,visionAutoRun;
        private FrameworkElement visionFrameCard;
        private Image visionAlertImage;
        private TextBlock visionAlertCaption;
        private bool visionStarting, visionAutoOwned, visionAutoStartedCamera;
        private string visionAutoSkippedSession, visionEvidenceSession, visionAutoCameraSession;
        private PrintJobPhase visionEvidencePhase;
        private Button visionInstall,visionCancelInstall;
        private ProgressBar visionInstallProgress;
        private CancellationTokenSource visionSetupCancellation;
        private bool visionChanging,visionStopping;
        private Border visionAlertBadge;

        private Grid VisionPage()
        {
            var page=new Grid();page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});page.RowDefinitions.Add(new RowDefinition());page.Children.Add(Stack(Text("Jet is keeping watch.",30),Gap(6),Text("Local camera diagnosis with optional automatic pause. Review every alert before resuming.",14,Muted),Gap(20)));
            var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(scroll,1);page.Children.Add(scroll);var content=Stack();scroll.Content=content;
            var status=Stack(Text("JET · LOCAL PRINT HEALTH",11,Amber),Gap(12));visionStatus=Text("Jet is off",22);status.Children.Add(visionStatus);status.Children.Add(Gap(12));var metrics=new Grid();metrics.ColumnDefinitions.Add(new ColumnDefinition());metrics.ColumnDefinitions.Add(new ColumnDefinition());visionScore=Text("—",36);visionEvidence=Text("No assessment yet",16,Muted);metrics.Children.Add(Stack(Text("MODEL SCORE",10,Muted),Gap(6),visionScore));var evidence=Stack(Text("SUSTAINED EVIDENCE",10,Muted),Gap(8),visionEvidence);Grid.SetColumn(evidence,1);metrics.Children.Add(evidence);status.Children.Add(metrics);status.Children.Add(Gap(14));visionAction=Text("Aim the webcam closely at the print area. Start with alerts only.",13,Muted);status.Children.Add(visionAction);status.Children.Add(Gap(14));var actions=new WrapPanel();actions.Children.Add(Button("Open camera view",delegate{ShowPage(2);}));var clear=Button("Clear alert",ClearVisionAlert);clear.Margin=new Thickness(8,0,0,0);actions.Children.Add(clear);status.Children.Add(actions);content.Children.Add(Card(status));content.Children.Add(Gap(16));
            visionAlertImage=new Image { MaxHeight=280, Stretch=Stretch.Uniform, HorizontalAlignment=HorizontalAlignment.Left };
            visionAlertCaption=Text("",12,Muted);
            visionFrameCard=Card(Stack(Text("Flagged camera frame",18),Gap(8),visionAlertImage,Gap(8),visionAlertCaption));
            visionFrameCard.Visibility=Visibility.Collapsed;
            content.Children.Add(visionFrameCard);
            var setup=Stack(Text("ONE-TIME MODEL SETUP",11,Amber),Gap(10),Text("The optional model download is about 200 MB. Analysis runs on this PC; camera images are not uploaded. Jet upscales low-resolution frames to a 1280-pixel long side for analysis; interpolation enlarges the image but cannot recover detail the webcam did not capture.",13,Muted),Gap(12));visionInstall=Button("Download local AI model (~200 MB)",async delegate{await InstallVisionModelAsync();},true);visionCancelInstall=Button("Cancel download",delegate{if(visionSetupCancellation!=null)visionSetupCancellation.Cancel();});visionCancelInstall.Visibility=Visibility.Collapsed;setup.Children.Add(visionInstall);setup.Children.Add(Gap(8));setup.Children.Add(visionCancelInstall);visionInstallProgress=new ProgressBar{Minimum=0,Maximum=100,Height=8,Foreground=Amber,Background=Line,Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,8)};setup.Children.Add(visionInstallProgress);visionSetupDetail=Text("",12,Muted);setup.Children.Add(visionSetupDetail);setup.Children.Add(Gap(12));visionEnabled=new CheckBox{Content="Enable local failure alerts",IsChecked=false};visionAutoPause=new CheckBox{Content="Automatically pause my USB prints",IsChecked=false};visionEnabled.Checked+=async delegate{if(!visionChanging)await StartVisionAsync();};visionEnabled.Unchecked+=async delegate{if(!visionChanging){visionAutoSkippedSession=printer.CurrentJob.SessionId;await StopVisionAsync();}};visionAutoPause.Checked+=delegate{visionPausePolicy.Enabled=true;vision.ResetEvidence();UpdateVisionAction();};visionAutoPause.Unchecked+=delegate{visionPausePolicy.Enabled=false;UpdateVisionAction();};setup.Children.Add(visionEnabled);
            visionAutoRun=new CheckBox{Content="Start camera and run AI automatically during prints",IsChecked=false};
            visionAutoRun.Checked+=delegate{WriteEmberPreference("vision-auto-run.txt","on");visionAutoSkippedSession=null;CheckAutomaticVision();};
            visionAutoRun.Unchecked+=delegate{WriteEmberPreference("vision-auto-run.txt","off");CheckAutomaticVision();};
            setup.Children.Add(visionAutoRun);
            setup.Children.Add(Text("With this enabled, the selected camera and local monitor start for a detected print and stop when it ends. Camera images stay on this PC. Automatic pause is a separate opt-in.",12,Muted));
            setup.Children.Add(visionAutoPause);setup.Children.Add(Text("Automatic pause applies only to USB jobs started in Cosmic Orbit, after 30 seconds of stable printing and repeated high scores. SD-card jobs produce alerts only. Resume manually after inspection; pausing command feed does not park the head or turn heaters off.",12,Muted));content.Children.Add(Card(setup));content.Children.Add(Gap(16));
            content.Children.Add(Card(Stack(Text("WHAT THIS CAN DETECT",11,Amber),Gap(10),Text("The model can flag visible failed-print patterns such as loose filament. Its score is not a probability or a guarantee. Lighting, camera angle, part geometry, and filament can cause false alerts or missed failures.",13,Muted),Gap(12),Text("Filament run-out needs a compatible sensor; this camera model cannot reliably detect an empty spool. It also cannot detect every mechanical or thermal malfunction.",13,Muted))));return page;
        }
        private void InitializeVision()
        {
            vision.Detection+=delegate(VisionDetection result){UI(delegate{HandleVisionDetection(result);});};
            vision.Error+=delegate(string message){UI(async delegate{Log("AI monitor: "+message);visionAutoSkippedSession=printer.CurrentJob.SessionId;SetVisionCheck(false);await StopVisionAsync();visionStatus.Text="AI stopped";visionAction.Text=message;});};UpdateVisionSetup();
        }
        private void SetVisionCheck(bool value){visionChanging=true;visionEnabled.IsChecked=value;visionChanging=false;}
        private void UpdateVisionSetup(){if(visionSetupDetail==null)return;visionSetupDetail.Text=vision.Status;visionEnabled.IsEnabled=vision.Available&&visionSetupCancellation==null;visionInstall.IsEnabled=visionSetupCancellation==null&&!vision.Running;visionInstall.Content=vision.Available?"Verify installed model":"Download local AI model (~200 MB)";}
        private async Task InstallVisionModelAsync()
        {
            if(!File.Exists(Path.Combine(Program.AppFolder,"Vision","CosmicOrbit.Vision.exe")))throw new InvalidOperationException("Extract the complete updated app folder to use local AI. The Vision runtime folder is missing.");
            visionSetupCancellation=new CancellationTokenSource();visionInstallProgress.Value=0;visionInstallProgress.Visibility=Visibility.Visible;visionCancelInstall.Visibility=Visibility.Visible;UpdateVisionSetup();
            try{await vision.InstallModelAsync(delegate(double progress){UI(delegate{visionInstallProgress.Value=progress*100;visionSetupDetail.Text="Downloading and verifying model · "+(progress*100).ToString("0")+"%";});},visionSetupCancellation.Token);visionSetupDetail.Text="Model installed and verified. Start your camera, then enable alerts.";Log("Local AI model installed and SHA-256 verified.");}
            catch(OperationCanceledException){visionSetupDetail.Text="Model download canceled. AI stays off.";}
            catch(Exception ex){visionSetupDetail.Text="Model setup failed: "+ex.Message;Log(visionSetupDetail.Text);}
            finally{visionSetupCancellation.Dispose();visionSetupCancellation=null;visionInstallProgress.Visibility=Visibility.Collapsed;visionCancelInstall.Visibility=Visibility.Collapsed;UpdateVisionSetup();}
        }
        private async Task StartVisionAsync()
        {
            if(!webcam.Running){SetVisionCheck(false);visionStatus.Text="Start camera preview first";visionAction.Text="Open Camera & timelapse, start the preview, and check the view.";return;}
            if(visionStarting||visionStopping||vision.Running)return;
            visionStarting=true;
            try{visionStatus.Text="Loading local model…";await vision.StartAsync();if(!visionEnabled.IsChecked.GetValueOrDefault())return;visionStatus.Text="Monitoring locally";visionScore.Text="—";visionEvidence.Text="Waiting for frames";ClearVisionAlert();UpdateVisionAction();}
            catch(OperationCanceledException){}
            catch(Exception ex){visionAutoSkippedSession=printer.CurrentJob.SessionId;SetVisionCheck(false);visionStatus.Text="AI could not start";visionAction.Text=ex.Message;Log("AI startup: "+ex.Message);}
            finally{visionStarting=false;if(!vision.Running)visionAutoOwned=false;UpdateVisionSetup();}
        }
        private async Task StopVisionAsync()
        {
            if(visionStopping)return;visionStopping=true;visionAutoOwned=false;SetVisionCheck(false);visionPausePolicy.Enabled=false;try{await vision.StopAsync();visionStatus.Text="AI is off";}catch(Exception ex){Log("AI shutdown: "+ex.Message);}finally{visionStopping=false;UpdateVisionSetup();UpdateVisionAction();}
        }
        private void HandleVisionDetection(VisionDetection result)
        {
            if(visionStopping||visionEnabled.IsChecked!=true||!vision.IsCurrentDetection(result))return;
            if(visionAutoOwned&&printer.CurrentJob.Phase!=PrintJobPhase.Printing)return;
            visionScore.Text=result.Score.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture);visionEvidence.Text=result.ConsecutiveFailures+" / 3 high-score checks";visionStatus.Text=result.ConsecutiveFailures>=3?"Possible print failure":result.ConsecutiveFailures>0?"Checking a possible issue":"Monitoring locally";visionStatus.Foreground=result.ConsecutiveFailures>0?Amber:Ink;
            if(result.Alert){ShowVisionEvidence(result);visionAlertBadge.Visibility=Visibility.Visible;footerText.Foreground=ColorBrush("#FF9C92");SetFooter("Possible print failure detected. Inspect the camera view.");SystemSounds.Exclamation.Play();Log("AI alert · model score "+result.Score.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture));}
            PrintJobSnapshot job=printer.CurrentJob;visionPausePolicy.Enabled=visionAutoPause.IsChecked==true;bool pause=visionPausePolicy.ShouldPause(result,job);
            if(pause&&printer.Connected&&printer.Printing&&!printer.Paused&&printer.CurrentJob.SessionId==job.SessionId){try{printer.Pause();visionAction.Text="USB command feed paused after sustained model alerts. Inspect the print before resuming.";Log("AI requested a pause of this app's USB print.");}catch(Exception ex){visionAction.Text="Pause could not be applied: "+ex.Message;Log(visionAction.Text);}}
            else UpdateVisionAction();
        }
        private void UpdateVisionAction(){if(visionAction==null)return;bool active=vision.Running&&!visionStopping&&visionEnabled.IsChecked==true;visionPausePolicy.Enabled=active&&visionAutoPause.IsChecked==true;visionAction.Text=!active?"Jet is off. Automatic pause is inactive.":visionAutoPause.IsChecked!=true?"Alerts only. Automatic pause is off.":printer.CurrentJob.Source!=PrintJobSource.Usb?"Automatic pause is armed for an Cosmic Orbit USB job. Other jobs receive alerts only.":printer.CurrentJob.Phase==PrintJobPhase.Paused?"USB print is paused. Inspect the print before resuming manually.":"Automatic USB pause is armed after 30 seconds of stable printing and three high-score checks.";}
        private void ClearVisionAlert(){vision.ResetEvidence();visionAlertImage.Source=null;visionFrameCard.Visibility=Visibility.Collapsed;if(visionAlertBadge!=null)visionAlertBadge.Visibility=Visibility.Collapsed;footerText.Foreground=Muted;visionEvidence.Text="Waiting for new evidence";UpdateVisionAction();}
        private void ObserveVisionJob(PrintJobSnapshot snapshot)
        {
            if (visionEvidenceSession != snapshot.SessionId || visionEvidencePhase != snapshot.Phase)
            {
                vision.ResetEvidence();
                visionEvidenceSession = snapshot.SessionId;
                visionEvidencePhase = snapshot.Phase;
            }
            visionPausePolicy.Enabled=vision.Running&&!visionStopping&&visionEnabled.IsChecked==true&&visionAutoPause.IsChecked==true;
            visionPausePolicy.ObserveJob(snapshot);
            UpdateVisionAction();
        }

        private async void CheckAutomaticVision()
        {
            if (visionAutoRun == null || visionStopping || cameraClosePending || Dispatcher.HasShutdownStarted) return;
            var job = printer.CurrentJob;
            bool activePrint = printer.Connected && !String.IsNullOrEmpty(job.SessionId) && !job.EndConfirmed &&
                (job.Phase == PrintJobPhase.Printing || job.Phase == PrintJobPhase.Paused);
            bool enabled = visionAutoRun.IsChecked == true;
            bool sessionChanged = visionAutoStartedCamera && job.SessionId != visionAutoCameraSession;
            if (visionAutoStartedCamera && (!enabled || !activePrint || sessionChanged || job.SessionId == visionAutoSkippedSession))
            {
                visionAutoStartedCamera = false;
                visionAutoCameraSession = null;
                if(visionAutoOwned||vision.Running){await StopVisionAsync();visionAutoOwned=false;}
                await ReleaseAutomaticCameraIfIdleAsync();
                return;
            }

            if ((!enabled || !activePrint || job.SessionId == visionAutoSkippedSession) && visionAutoOwned)
            {
                await StopVisionAsync();visionAutoOwned=false;
                await ReleaseAutomaticCameraIfIdleAsync();
                return;
            }
            if (!enabled || !activePrint || job.SessionId == visionAutoSkippedSession ||
                !vision.Available || visionSetupCancellation != null) return;

            if (!webcam.Running && !cameraStarting && !cameraStopping)
            {
                if (cameraDevices.SelectedItem == null) RefreshCameras();
                if (cameraDevices.SelectedItem == null)
                {
                    visionAutoSkippedSession = job.SessionId;
                    visionAction.Text = "Automatic AI needs a selected webcam. Choose one under Camera & timelapse, then retry on the next print.";
                    return;
                }
                visionAutoStartedCamera = true;
                visionAutoCameraSession = job.SessionId;
                await StartCameraAsync(true,"vision");
                if (!webcam.Running)
                {
                    visionAutoStartedCamera = false;
                    visionAutoCameraSession = null;
                    visionAutoSkippedSession = job.SessionId;
                }
                return;
            }

            bool eligible = webcam.Running && !cameraStopping && latestCameraFrame != null;
            if (eligible && !visionStarting && !vision.Running)
            {
                visionAutoOwned = true;
                SetVisionCheck(true);
                await StartVisionAsync();
            }
        }

        private void ShowVisionEvidence(VisionDetection result)
        {
            var frame = result.EvidenceFrame;
            if (frame == null) return;
            var source = BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Bgr24,null,frame.Pixels,frame.Stride);
            double scale = Math.Min(1, Math.Min(640.0/frame.Width, 480.0/frame.Height));
            int width = Math.Max(1,(int)(frame.Width*scale)), height = Math.Max(1,(int)(frame.Height*scale));
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawImage(source,new Rect(0,0,width,height));
                var box = result.EvidenceBox;
                if (box != null)
                    dc.DrawRectangle(null,new Pen(ColorBrush("#FF879B"),2),
                        new Rect(box.X1*width,box.Y1*height,(box.X2-box.X1)*width,(box.Y2-box.Y1)*height));
            }
            var rendered = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            rendered.Render(drawing);
            rendered.Freeze();
            visionAlertImage.Source = rendered;
            visionAlertCaption.Text = "Captured " + result.TimestampUtc.ToLocalTime().ToString("T") +
                " · " + result.Score.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture) + " model score";
            visionFrameCard.Visibility = Visibility.Visible;
        }
    }
}