using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private bool scanningUsb, usbClosing;
        private string lastInstance, blockedInstance;
        private int usbGeneration;
        private string UsbPausePath {get {return System.IO.Path.Combine(Program.DataFolder,"usb-auto-off");}}
        private bool AutoAllowed {get {return !usbClosing && !Program.SkipUsb && autoConnectToggle.IsChecked==true;}}
        private void SaveUsbChoice()
        {
            usbGeneration++;
            lastAutoConnectAttemptUtc=DateTime.MinValue;
            blockedInstance=null;
            if(Program.SkipUsb)return;
            try {
                if(AutoAllowed)File.Delete(UsbPausePath);
                else File.WriteAllText(UsbPausePath,"Manual connection only.");
            }catch(Exception ex){Log("Could not save USB preference: "+ex.Message);}
            if(AutoAllowed)TryAutoConnectPrinter();
            else if(!printer.Connected && !printer.Connecting)printerState.Text="Automatic USB off. Choose a port below.";
        }
        private void StartAutoConnectWatcher()
        {
            if(Program.SkipUsb)return;
            autoConnectTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
            autoConnectTimer.Tick+=delegate{TryAutoConnectPrinter();};
            autoConnectTimer.Start();
            TryAutoConnectPrinter();
        }
        private async void TryAutoConnectPrinter()
        {
            if(!AutoAllowed || scanningUsb || printer.Connected || printer.Connecting)return;
            if(printer.HoldReconnect) {
                printerState.Text="Inspect the printer after the interruption. Use Connect to reconnect manually.";
                return;
            }
            int ticket=usbGeneration;
            scanningUsb=true;
            try {
                var candidates=await Task.Run(()=>UsbDevice.Scan());
                if(ticket!=usbGeneration || !AutoAllowed || printer.Connected || printer.Connecting || printer.HoldReconnect)return;
                if(!candidates.Any(c=>c.Instance==blockedInstance))blockedInstance=null;
                var choice=UsbDevice.Choose(candidates);
                if(choice==null) {
                    lastInstance=null;
                    printerState.Text=candidates.Length>1 ? "Multiple USB adapters. Choose the Ender in Connection settings." :
                      "Looking for Ender USB… Check power, data cable and driver.";
                    return;
                }
                if(blockedInstance==choice.Instance) {
                    printerState.Text="Could not verify an Ender-3 V3 SE on "+choice.Port+". Check the device or use manual settings.";
                    return;
                }
                if(lastInstance==choice.Instance && (DateTime.UtcNow-lastAutoConnectAttemptUtc).TotalSeconds<12)return;
                lastInstance=choice.Instance;
                lastAutoConnectAttemptUtc=DateTime.UtcNow;
                chosenPort=choice.Port;
                RefreshPorts();
                if(!String.Equals(ports.SelectedItem as string,choice.Port,StringComparison.OrdinalIgnoreCase))return;
                baud.SelectedIndex=0;
                printer.ConnectEnder(choice.Port);
                printerState.Text="Checking Ender on "+choice.Port+"…";
            }catch(Exception ex){
                if(!AutoAllowed || ticket!=usbGeneration)return;
                printerState.Text="USB unavailable. Close other printer apps. Retrying automatically.";
                Log("USB scan: "+ex.Message);
            }finally{scanningUsb=false;}
        }
    }
}
