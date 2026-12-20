using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private PrintProgressTracker progressTracker=new PrintProgressTracker();

        private DispatcherTimer printUiTimer;
        private TextBlock progressJob,progressPhase,progressPercent,progressElapsed,progressRemaining,progressFinish,progressHint;
        private ProgressBar detailedProgress;
        private Button quickPrint,quickPause,quickResume,quickCancel;


        private Border progressStateBadge;
        private bool progressDemo;
        private StackPanel printEventList;
        private CheckBox printAlertSounds;
        private TextBlock printEventEmpty;
        private string lastTimelinePhaseKey="";

        private Border PrintEventsCard()
        {
            printEventList=new StackPanel();printEventEmpty=Text("Quiet skies. Print and connection events will appear here.",12,Muted);printEventList.Children.Add(printEventEmpty);
            printAlertSounds=new CheckBox{Content="Sound alerts",IsChecked=false,FontSize=12};
            var header=new Grid();header.ColumnDefinitions.Add(new ColumnDefinition());header.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});header.Children.Add(Stack(Text("FLIGHT LOG",10,Amber),Gap(4),Text("Recent printer events",16)));Grid.SetColumn(printAlertSounds,1);header.Children.Add(printAlertSounds);
            var body=Stack(header,Gap(12),printEventList);return Card(body,new Thickness(16));
        }
        private void RecordPrintEvent(string title,string detail)
        {
            if(printEventList==null)return;if(printEventEmpty!=null){printEventList.Children.Clear();printEventEmpty=null;}
            var row=new Grid{Margin=new Thickness(0,4,0,4)};row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(58)});row.ColumnDefinitions.Add(new ColumnDefinition());var stamp=Text(DateTime.Now.ToString("HH:mm:ss",CultureInfo.CurrentCulture),10,Muted);stamp.VerticalAlignment=VerticalAlignment.Top;row.Children.Add(stamp);var content=Stack(Text(title,12),Text(detail,10,Muted));Grid.SetColumn(content,1);row.Children.Add(content);printEventList.Children.Insert(0,row);while(printEventList.Children.Count>6)printEventList.Children.RemoveAt(printEventList.Children.Count-1);
            if(printAlertSounds!=null&&printAlertSounds.IsChecked==true&&(title.IndexOf("complete",StringComparison.OrdinalIgnoreCase)>=0||title.IndexOf("lost",StringComparison.OrdinalIgnoreCase)>=0||title.IndexOf("failure",StringComparison.OrdinalIgnoreCase)>=0||title.IndexOf("interrupted",StringComparison.OrdinalIgnoreCase)>=0))try{System.Media.SystemSounds.Asterisk.Play();}catch{}
        }
        private void ObservePrintJobEvent(PrintJobSnapshot snapshot)
        {
            if(snapshot==null||snapshot.Phase==PrintJobPhase.Idle)return;string key=(snapshot.SessionId??"")+"|"+snapshot.Phase.ToString();if(key==lastTimelinePhaseKey)return;lastTimelinePhaseKey=key;string source=snapshot.Source==PrintJobSource.StorageCard?"SD card":"USB";string name=String.IsNullOrEmpty(snapshot.Name)?source+" print":Path.GetFileName(snapshot.Name);string phase=snapshot.Phase.ToString();if(phase=="Starting")RecordPrintEvent("Print starting",name+" · "+source);else if(phase=="Printing")RecordPrintEvent("Print in progress",name);else if(phase=="Paused")RecordPrintEvent("Print paused",name);else if(phase=="Completed")RecordPrintEvent("Print complete",name);else if(phase=="Interrupted")RecordPrintEvent("Print interrupted",name+" · check the printer before continuing");else if(phase=="Canceled")RecordPrintEvent("Print canceled",name);else if(phase=="Finishing")RecordPrintEvent("Print finishing",name);
        }
        private void ObservePrintLog(string message)
        {
            if(String.IsNullOrWhiteSpace(message))return;string lower=message.ToLowerInvariant();if(lower.Contains("auto-connect")||lower.Contains("automatic usb connection"))return;if(lower.StartsWith("opened ")||lower.Contains("serial port")&&lower.Contains("open"))RecordPrintEvent("USB link connected",message);else if(lower.Contains("connection stopped")||lower.Contains("connection lost")||lower.Contains("serial port closed")||lower.Contains("disconnected"))RecordPrintEvent("USB link lost",message);else if(lower.Contains("clog-recovery")||lower.Contains("clog recovery")||lower.Contains("lifted z")||lower.Contains("z lift completed"))RecordPrintEvent("Clog recovery",message);else if(lower.Contains("return & resume")||lower.Contains("returning z")||lower.Contains("returning the nozzle")||lower.Contains("nozzle returned"))RecordPrintEvent("Recovery return",message);
        }

        private Border PrintJobCard()
        {
            var panel=Stack();var header=new Grid();header.ColumnDefinitions.Add(new ColumnDefinition());header.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            progressJob=Text("No print is running",21);var name=Stack(Text("CURRENT PRINT",10,Amber),Gap(6),progressJob);header.Children.Add(name);
            progressPhase=Text("Ready",12,Muted);progressStateBadge=new Border{BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(12,6,12,6),VerticalAlignment=VerticalAlignment.Center,Child=progressPhase};Grid.SetColumn(progressStateBadge,1);header.Children.Add(progressStateBadge);panel.Children.Add(header);panel.Children.Add(Gap(14));
            panel.Children.Add(PrintVisualizationPanel());
            var barRow=new Grid();barRow.ColumnDefinitions.Add(new ColumnDefinition());barRow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(82)});detailedProgress=new ProgressBar{Minimum=0,Maximum=100,Height=14,Background=ColorBrush("#273A5F"),Foreground=Amber,VerticalAlignment=VerticalAlignment.Center};barRow.Children.Add(detailedProgress);progressPercent=Text("—",25,Amber);progressPercent.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(progressPercent,1);barRow.Children.Add(progressPercent);panel.Children.Add(barRow);panel.Children.Add(Gap(16));
            var stats=new Grid();for(int i=0;i<3;i++)stats.ColumnDefinitions.Add(new ColumnDefinition());progressElapsed=Text("—",22);progressRemaining=Text("—",22);progressFinish=Text("—",22);var elapsed=Stack(Text("ELAPSED",10,Muted),Gap(5),progressElapsed);var remain=Stack(Text("ESTIMATED REMAINING",10,Muted),Gap(5),progressRemaining);var finish=Stack(Text("ESTIMATED FINISH",10,Muted),Gap(5),progressFinish);stats.Children.Add(elapsed);Grid.SetColumn(remain,1);stats.Children.Add(remain);Grid.SetColumn(finish,2);stats.Children.Add(finish);panel.Children.Add(stats);panel.Children.Add(Gap(10));progressHint=Text("Slice or open G-code, then start a USB job or connect to monitor a storage-card print.",11,Muted);panel.Children.Add(progressHint);panel.Children.Add(Gap(14));
            var actions=new WrapPanel();quickPrint=Button("Start selected job…",delegate{startButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));},true);quickPause=Button("Pause",delegate{pauseButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));});quickResume=Button("Resume",delegate{resumeButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));});quickCancel=Button("Cancel…",delegate{cancelPrintButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));});foreach(var b in new[]{quickPrint,quickPause,quickResume,quickCancel}){b.Margin=new Thickness(0,0,8,0);b.Padding=new Thickness(12,8,12,8);actions.Children.Add(b);}panel.Children.Add(actions);return Card(panel);
        }
        private void InitializePrintProgress()
        {
            TaskbarItemInfo=new TaskbarItemInfo();
            printer.JobUpdated+=delegate(PrintJobSnapshot snapshot){UI(delegate{progressTracker.Update(snapshot);ObservePrintJobEvent(snapshot);UpdateSleepPrevention();ObserveVisionJob(snapshot);CheckAutomaticTimelapse();CheckAutomaticVision();ObservePresetPrint(snapshot);RenderPrintProgress();ObserveEmberPrint(snapshot);});};
            progressTracker.Update(printer.CurrentJob);printUiTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};printUiTimer.Tick+=delegate{RenderPrintProgress();UpdateOffsetControls();CheckAutomaticTimelapse();CheckAutomaticVision();UpdateSleepPrevention();};printUiTimer.Start();RenderPrintProgress();
        }
        private void RenderPrintProgress()
        {
            if(detailedProgress==null)return;PrintProgressView view=progressTracker.Tick();
            bool idle=view.Source==PrintJobSource.None||view.Phase==PrintJobPhase.Idle;bool active=view.Phase==PrintJobPhase.Starting||view.Phase==PrintJobPhase.Printing||view.Phase==PrintJobPhase.Paused||view.Phase==PrintJobPhase.Finishing;
            progressJob.Text=idle?(gcodePath==null?"No print is running":Path.GetFileName(gcodePath)):view.JobName;
            progressPhase.Text=idle?"Ready":(view.Source==PrintJobSource.StorageCard?"SD · ":"USB · ")+(view.EndConfirmed&&view.Phase==PrintJobPhase.Interrupted?"Print ended":view.Status);
            Brush accent=view.Phase==PrintJobPhase.Completed&&view.CompletionConfirmed?ColorBrush("#91F2C5"):view.Phase==PrintJobPhase.Paused?ColorBrush("#C2ADFF"):view.Phase==PrintJobPhase.Interrupted||view.Phase==PrintJobPhase.Canceled?ColorBrush("#FF879B"):Amber;
            detailedProgress.Foreground=accent;progressPercent.Foreground=accent;progressPhase.Foreground=accent;progressStateBadge.BorderBrush=accent;
            detailedProgress.IsIndeterminate=active&&!view.Percent.HasValue;detailedProgress.Value=view.Percent??0;progressPercent.Text=view.Percent.HasValue?view.Percent.Value.ToString(view.Percent.Value>=99?"0.0":"0",CultureInfo.InvariantCulture)+"%":"—";if(printProgress!=null)printProgress.Value=view.Percent??0;
            progressElapsed.Text=idle?"—":DurationLabel(view.Elapsed)+(view.ElapsedIsObserved?" observed":"");progressRemaining.Text=view.Remaining.HasValue?DurationLabel(view.Remaining.Value):view.Phase==PrintJobPhase.Paused?"Paused":active?"Calculating…":"—";progressFinish.Text=view.EstimatedFinishLocal.HasValue?view.EstimatedFinishLocal.Value.ToString("h:mm tt",CultureInfo.CurrentCulture):"—";
            progressHint.Text=idle?"Connect to the printer for live progress. Slicer estimates adjust as the print runs.":view.EstimateNote;
            if(printer.ClogRecoveryMoving)progressHint.Text="The printer is completing the clog-recovery lift or return. Wait for the move to finish.";
            else if(printer.ClogRecoveryLifted)progressHint.Text="Z is raised for clog clearing. Clear the blockage, then choose Return & resume.";
            if(progressDemo){progressJob.Text="Interface preview · "+view.JobName;progressPhase.Text="Preview · "+view.Status;progressHint.Text="Simulated display values for interface testing. No printer is connected.";}
            if(quickPrint!=null&&startButton!=null){quickPrint.IsEnabled=startButton.IsEnabled;quickPause.IsEnabled=pauseButton.IsEnabled;quickResume.IsEnabled=resumeButton.IsEnabled;quickResume.Content=printer.ClogRecoveryLifted?"Return & resume":"Resume";quickCancel.IsEnabled=cancelPrintButton.IsEnabled;}
            TaskbarItemInfo.ProgressState=idle?TaskbarItemProgressState.None:view.Phase==PrintJobPhase.Paused?TaskbarItemProgressState.Paused:view.Phase==PrintJobPhase.Interrupted||view.Phase==PrintJobPhase.Canceled?TaskbarItemProgressState.Error:active&&!view.Percent.HasValue?TaskbarItemProgressState.Indeterminate:TaskbarItemProgressState.Normal;TaskbarItemInfo.ProgressValue=(view.Percent??0)/100; 
            RenderPrintVisualization(view);
        }
        private static string DurationLabel(TimeSpan value){if(value<TimeSpan.Zero)value=TimeSpan.Zero;return value.TotalHours>=1?String.Format(CultureInfo.InvariantCulture,"{0}h {1:00}m",(int)value.TotalHours,value.Minutes):String.Format(CultureInfo.InvariantCulture,"{0}m {1:00}s",(int)value.TotalMinutes,value.Seconds);}
        private async Task ReadJobTimingAsync(string path)
        {
            try{GcodeTiming timing=await Task.Run(()=>GcodeTiming.Load(path));if(path!=gcodePath)return;progressTracker.SetSelectedTiming(timing);RenderPrintProgress();}
            catch(Exception ex){Log("Time estimate unavailable: "+ex.Message);}
        }
        internal void LoadProgressSmokeDemo(string path)
        {
            if(String.IsNullOrEmpty(path))return;GcodeTiming timing=GcodeTiming.Load(path);DateTime now=DateTime.UtcNow.AddMinutes(-6);progressTracker=new PrintProgressTracker(delegate{return now;});progressTracker.SetSelectedTiming(timing);var snapshot=new PrintJobSnapshot{SessionId="interface-preview-only",Name=Path.GetFileName(path),Source=PrintJobSource.Usb,Phase=PrintJobPhase.Printing,TotalUnits=timing.TotalCommands,CompletedUnits=0,ProgressFraction=0,StartedAtUtc=now,StartTimeKnown=true};progressTracker.Update(snapshot);now=now.AddMinutes(2);snapshot.CompletedUnits=(long)(timing.TotalCommands*.25);snapshot.ProgressFraction=.25;progressTracker.Update(snapshot);now=now.AddMinutes(4);snapshot.CompletedUnits=(long)(timing.TotalCommands*.65);snapshot.ProgressFraction=.65;progressTracker.Update(snapshot);progressDemo=true;ShowPage(1);AttachPrintPlan(selectedToolpathLoad, snapshot.SessionId);
        }
    }
}