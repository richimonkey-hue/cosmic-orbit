using System;
using System.IO.Ports;
using System.Management;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PrintDesk
{
    internal sealed class UsbDevice
    {
        internal string Port, Instance, Label;
        internal bool Named;
        internal static UsbDevice Parse(string instance, string label, string[] active)
        {
            if (String.IsNullOrEmpty(instance) || !instance.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)) return null;
            Match port = Regex.Match(label ?? "", @"\((COM[1-9]\d*)\)\s*$", RegexOptions.IgnoreCase);
            if (!port.Success || !active.Contains(port.Groups[1].Value, StringComparer.OrdinalIgnoreCase)) return null;
            bool named = PrinterTransport.EnderName(label);
            // Generic WCH bridges are candidates only. No motion/control based on VID/PID.
            if (!named && !Regex.IsMatch(instance, @"^USB\\VID_1A86&PID_(7523|5523|55D4)(?:&|\\)", RegexOptions.IgnoreCase)) return null;
            return new UsbDevice { Port=port.Groups[1].Value.ToUpperInvariant(), Instance=instance, Named=named, Label=label };
        }

        internal static UsbDevice[] Scan()
        {
            var active = SerialPort.GetPortNames();
            if (active.Length == 0) return new UsbDevice[0];
            var found = new List<UsbDevice>();
            using (var search = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ClassGuid='{4D36E978-E325-11CE-BFC1-08002BE10318}'"))
            {
                search.Options.Timeout=TimeSpan.FromSeconds(6);
                using (var results=search.Get())
                foreach (ManagementObject row in results)
                using (row)
                {
                    if (Convert.ToInt32(row["ConfigManagerErrorCode"])!=0) continue;
                    var item=Parse(row["PNPDeviceID"] as string, row["Name"] as string, active);
                    if (item!=null) found.Add(item);
                }
            }
            return found.ToArray();
        }
        internal static UsbDevice Choose(UsbDevice[] all)
        {
            var named=all.Where(x=>x.Named).ToArray();
            if (named.Length==1) return named[0];
            return all.Length==1 ? all[0] : null;
        }
    }
}
