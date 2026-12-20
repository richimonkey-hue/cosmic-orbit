using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private TextBlock offsetReported, offsetDraft;
        private Button offsetRead, offsetApply, offsetSave, offsetMinus, offsetPlus, offsetPreset;
        private double? offsetEdit, offsetLastReport;
        private Border ZOffsetCard()
        {
            offsetReported=Text("Read the printer's current offset first.",16);
            offsetDraft=Text("— mm",30,Amber);
            offsetRead=Button("Read offset",delegate{printer.ReadProbeOffset();});
            offsetMinus=Button("− 0.02 mm",delegate{AdjustOffset(-.02);});
            offsetPlus=Button("+ 0.02 mm",delegate{AdjustOffset(.02);});
            offsetApply=Button("Apply offset",delegate{
                if(!offsetEdit.HasValue)return;
                printer.ApplyProbeOffset(offsetEdit.Value);
                SetFooter("Offset requested. Waiting for the printer's readback.");
            },true);
            offsetSave=Button("Save to printer",delegate{
                printer.SaveProbeOffset();
                SetFooter("Save requested. Check Activity log for the printer's response.");
            });
            offsetPreset=Button("Use filament reference",delegate{
                double? reference=FilamentOffset(material.SelectedItem as string);
                if(!reference.HasValue||!CanLoadOffsetReference(printer.ProbeOffset,reference.Value))return;
                offsetEdit=reference;
                UpdateOffsetControls();
            });
            offsetPreset.ToolTip="Copy the selected filament’s reference into the draft. Use Apply to send it.";
            var buttons=new WrapPanel();
            foreach(var button in new[]{offsetRead,offsetMinus,offsetPlus,offsetPreset,offsetApply,offsetSave})
            {button.Margin=new Thickness(0,4,10,4);buttons.Children.Add(button);}
            return Card(Stack(Text("Z offset tuning",22),Gap(8),offsetReported,offsetDraft,buttons,Gap(8),
                Text("Tune between prints with the printer connected and idle. Minus brings the next first layer closer to the bed; plus moves it farther away. Buttons edit a draft. Apply sends it, then Save stores printer settings. Maximum change per apply is 0.20 mm.",13,Muted)));
        }
        private void AdjustOffset(double amount)
        {
            if(!offsetEdit.HasValue||!printer.ProbeOffset.HasValue)return;
            double value=Math.Round(offsetEdit.Value+amount,2);
            if(Math.Abs(value-printer.ProbeOffset.Value)>.200001)return;
            offsetEdit=value;UpdateOffsetControls();
        }
        private static bool CanLoadOffsetReference(double? current,double reference)
        {
            return current.HasValue&&Math.Abs(reference-current.Value)<=.200001;
        }
        private void UpdateOffsetControls()
        {
            if(offsetRead==null)return;
            double? value=printer.Connected?printer.ProbeOffset:null;
            if(value!=offsetLastReport){offsetEdit=value;offsetLastReport=value;}
            bool idle=printer.Connected&&!printer.Busy;
            double? reference=FilamentOffset(material.SelectedItem as string);
            offsetPreset.Content=reference.HasValue
                ? "Draft "+(material.SelectedItem as string)+" "+reference.Value.ToString("0.00",CultureInfo.InvariantCulture)+" mm"
                : "No TPU reference";
            offsetPreset.IsEnabled=idle&&reference.HasValue&&CanLoadOffsetReference(value,reference.Value);
            offsetRead.IsEnabled=idle;
            offsetMinus.IsEnabled=offsetPlus.IsEnabled=offsetApply.IsEnabled=idle&&value.HasValue;
            offsetSave.IsEnabled=idle&&value.HasValue&&offsetEdit==value;
            offsetReported.Text=value.HasValue?"Printer reports "+value.Value.ToString("0.00",CultureInfo.InvariantCulture)+" mm":"Read offset while idle. Unsupported firmware leaves tuning disabled.";
            offsetDraft.Text=offsetEdit.HasValue?offsetEdit.Value.ToString("0.00",CultureInfo.InvariantCulture)+" mm":"— mm";
        }
    }
}
