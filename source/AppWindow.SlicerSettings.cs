using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private TextBox walls, topLayers, bottomLayers, brimWidth, firstLayerSpeed, outerWallSpeed,
            innerWallSpeed, infillSpeed, travelSpeed, supportAngle;
        private ComboBox fillPattern, supportChoice;
        private CheckBox brim, plateSupports, ecoFilament;
        private ComboBox sliceQuality;
        private TextBlock presetUsage;
        private string slicedProfileKey, countedUsbSession, countedUsbProfile;
        private readonly SliceProfileStore printProfiles = new SliceProfileStore(Path.Combine(Program.DataFolder, "slice-profiles.json"));
        private TextBlock materialSummary, materialOffset, effectiveSettings;
        private TextBox acceleration, outerAcceleration, innerAcceleration, travelAcceleration;
        private bool fillingSliceDefaults;
        private Button fullSlicer;

        private StackPanel SlicerSettings()
        {
            var panel = Stack(Text("Print settings", 20), Gap(12));
            material = Choice(panel, "Filament", "PLA", "PETG", "TPU");
            materialSummary = Text("", 14, Ink);
            materialOffset = Text("", 12, Muted);
            panel.Children.Add(new Border
            {
                Background = ColorBrush("#172747"), BorderBrush = ColorBrush("#3D5E89"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 14),
                Child = Stack(materialSummary, Gap(4), materialOffset)
            });

            sliceQuality = Choice(panel, "Quality preset", QualityPreset.All.Select(preset => preset.Label).ToArray());
            ecoFilament = new CheckBox
            {
                Content = "Filament Eco (this slice only)",
                ToolTip = "Caps inside fill at 8%. Does not change walls, surfaces, supports, temperature, or flow."
            };
            panel.Children.Add(ecoFilament);
            panel.Children.Add(Text("Decorative PLA/PETG only. Keep Eco off for clips, snap-fits, and load-bearing parts.", 11, Muted));
            supportChoice = Choice(panel, "Supports", "Off", "Auto · standard", "Auto · tree");
            panel.Children.Add(Text("Supports hold up steep overhangs and are removed after printing.", 11, Muted));
            brim = new CheckBox { Content = "Add a brim for better grip", ToolTip = "A removable edge around the model helps it stay on the bed." };
            panel.Children.Add(brim);

            var advanced = Stack();
            var detail = Stack();
            layer = Input(detail, "Layer height (mm)", "0.20");
            infill = Input(detail, "Inside fill (%)", "15");
            infill.ToolTip = "How much plastic fills the inside. Higher values add material and time.";
            fillPattern = Choice(detail, "Inside pattern", "Zigzag", "Grid", "Gyroid");
            walls = Input(detail, "Wall count", "3");
            topLayers = Input(detail, "Solid top layers", "4");
            bottomLayers = Input(detail, "Solid bottom layers", "4");
            advanced.Children.Add(SettingsSection("Detail and strength", detail));

            var heat = Stack();
            nozzle = Input(heat, "Nozzle (°C)", "205");
            bed = Input(heat, "Bed (°C)", "60");
            advanced.Children.Add(SettingsSection("Temperatures", heat));

            var adhesion = Stack();
            brimWidth = Input(adhesion, "Brim width (mm)", "5");
            supportAngle = Input(adhesion, "Support threshold angle (°)", "30");
            supportAngle.ToolTip = "Angle from horizontal. A higher threshold supports more overhangs.";
            plateSupports = new CheckBox { Content = "Start supports on the bed only" };
            adhesion.Children.Add(plateSupports);
            advanced.Children.Add(SettingsSection("Supports and bed grip", adhesion));

            var speed = Stack();
            firstLayerSpeed = Input(speed, "First-layer walls (mm/s)", "30");
            outerWallSpeed = Input(speed, "Outside walls (mm/s)", "60");
            innerWallSpeed = Input(speed, "Inside walls (mm/s)", "90");
            infillSpeed = Input(speed, "Inside fill (mm/s)", "120");
            travelSpeed = Input(speed, "Travel without printing (mm/s)", "150");
            acceleration = Input(speed, "Print acceleration (mm/s²)", "2500");
            outerAcceleration = Input(speed, "Outside wall acceleration (mm/s²)", "1000");
            innerAcceleration = Input(speed, "Inside wall acceleration (mm/s²)", "2000");
            travelAcceleration = Input(speed, "Travel acceleration (mm/s²)", "2500");
            advanced.Children.Add(SettingsSection("Speeds and acceleration", speed));

            effectiveSettings = Text("", 12, Ink);
            effectiveSettings.TextWrapping = TextWrapping.Wrap;
            var reset = Button("Reset this filament and quality preset", delegate
            {
                if (!printProfiles.Reset(SelectedMaterial, sliceQuality.SelectedIndex))
                    SetFooter("Could not save the reset. Check that the app’s Data folder is writable.");
                LoadSliceProfile();
            });
            presetUsage = Text("", 11, Muted);
            panel.Children.Add(SettingsSection("Effective settings and preset usage", Stack(effectiveSettings, Gap(8), presetUsage, Gap(8), reset)));
            panel.Children.Add(SettingsSection("More slicer settings", advanced));

            foreach (var field in new[] { layer, nozzle, bed, firstLayerSpeed, outerWallSpeed,
                innerWallSpeed, infillSpeed, travelSpeed, acceleration, outerAcceleration,
                innerAcceleration, travelAcceleration, infill, walls, topLayers, bottomLayers, brimWidth, supportAngle })
            {
                field.TextChanged += delegate { if (!fillingSliceDefaults) UpdateEffectiveSettings(); };
                field.LostKeyboardFocus += delegate { RememberSliceProfile(); };
            }
            fillPattern.SelectionChanged += delegate { SliceControlChanged(); };
            material.SelectedItem = printProfiles.Material;
            sliceQuality.SelectedIndex = printProfiles.Preset(SelectedMaterial);
            material.SelectionChanged += delegate
            {
                if (fillingSliceDefaults || material.SelectedIndex < 0) return;
                offsetEdit = offsetLastReport;
                fillingSliceDefaults = true;
                try { sliceQuality.SelectedIndex = printProfiles.Preset(SelectedMaterial); }
                finally { fillingSliceDefaults = false; }
                SelectSliceProfile();
            };
            sliceQuality.SelectionChanged += delegate { if (!fillingSliceDefaults && sliceQuality.SelectedIndex >= 0) SelectSliceProfile(); };
            brim.Checked += delegate { SliceControlChanged(); };
            brim.Unchecked += delegate { SliceControlChanged(); };
            plateSupports.Checked += delegate { SliceControlChanged(); };
            plateSupports.Unchecked += delegate { SliceControlChanged(); };
            supportChoice.SelectionChanged += delegate { SliceControlChanged(); };
            ecoFilament.Checked += delegate { if (!fillingSliceDefaults) UpdateEffectiveSettings(); };
            ecoFilament.Unchecked += delegate { if (!fillingSliceDefaults) UpdateEffectiveSettings(); };
            LoadSliceProfile();
            return panel;
        }

        private ComboBox Choice(StackPanel panel, string label, params string[] choices)
        {
            var control = new ComboBox { ItemsSource = choices, SelectedIndex = 0 };
            System.Windows.Automation.AutomationProperties.SetName(control, label);
            panel.Children.Add(Text(label, 12, Muted));
            panel.Children.Add(Gap(5));
            panel.Children.Add(control);
            panel.Children.Add(Gap(10));
            return control;
        }

        private Expander SettingsSection(string title, FrameworkElement content)
        {
            return new Expander
            {
                Header = title, Foreground = Ink, Padding = new Thickness(0, 9, 0, 0),
                Margin = new Thickness(0, 3, 0, 9), Content = content
            };
        }

        private string SelectedMaterial { get { return material.SelectedItem as string; } }
        private void SelectSliceProfile()
        {
            bool saved = printProfiles.Select(SelectedMaterial, sliceQuality.SelectedIndex);
            LoadSliceProfile();
            if (!saved) SetFooter("Could not save the selected preset. Check that the app’s Data folder is writable.");
        }

        private void LoadSliceProfile()
        {
            var saved = printProfiles.Get(SelectedMaterial, sliceQuality.SelectedIndex);
            var defaults = QualityPreset.All[sliceQuality.SelectedIndex].Settings(SelectedMaterial);
            fillingSliceDefaults = true;
            try
            {
                bool good = saved != null && saved.Options != null && saved.Options.Material == SelectedMaterial;
                if (good)
                {
                    LoadSliceControls(saved.Options, saved.BedOnly, saved.InactiveBrimWidth, saved.InactiveSupportAngle);
                    try { ReadBaseSliceSettings(); }
                    catch (ArgumentException) { good = false; }
                }
                if (!good) LoadSliceControls(defaults, false);
                ecoFilament.IsChecked = false;
                ecoFilament.IsEnabled = SelectedMaterial != "TPU";
                UpdateAdhesionControls();
            }
            finally { fillingSliceDefaults = false; }
            ApplyMaterialPreset();
            UpdateEffectiveSettings();
        }

        private void LoadSliceControls(SliceOptions value, bool bedOnly, int inactiveBrim = 5, int inactiveSupport = 30)
        {
            SetSliceText(layer, value.LayerHeight);
            SetSliceText(nozzle, value.Nozzle);
            SetSliceText(bed, value.Bed);
            SetSliceText(infill, value.Infill);
            SetSliceText(walls, value.WallCount);
            SetSliceText(topLayers, value.TopLayers);
            SetSliceText(bottomLayers, value.BottomLayers);
            SetSliceText(brimWidth, value.BrimWidth == 0 ? inactiveBrim : value.BrimWidth);
            SetSliceText(supportAngle, value.Supports ? value.SupportAngle : inactiveSupport);
            SetSliceText(firstLayerSpeed, value.FirstLayerSpeed);
            SetSliceText(outerWallSpeed, value.OuterWallSpeed);
            SetSliceText(innerWallSpeed, value.InnerWallSpeed);
            SetSliceText(infillSpeed, value.InfillSpeed);
            SetSliceText(travelSpeed, value.TravelSpeed);
            SetSliceText(acceleration, value.Acceleration);
            SetSliceText(outerAcceleration, value.OuterWallAcceleration);
            SetSliceText(innerAcceleration, value.InnerWallAcceleration);
            SetSliceText(travelAcceleration, value.TravelAcceleration);
            fillPattern.SelectedIndex = value.InfillPattern == "gyroid" ? 2 : value.InfillPattern == "grid" ? 1 : 0;
            supportChoice.SelectedIndex = !value.Supports ? 0 : value.TreeSupports ? 2 : 1;
            brim.IsChecked = value.BrimWidth > 0;
            plateSupports.IsChecked = bedOnly;
        }

        private static void SetSliceText(TextBox field, object value)
        {
            field.Text = Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private void SliceControlChanged()
        {
            if (fillingSliceDefaults) return;
            UpdateAdhesionControls();
            UpdateEffectiveSettings();
            RememberSliceProfile();
        }

        private void RememberSliceProfile()
        {
            if (fillingSliceDefaults || material.SelectedIndex < 0 || sliceQuality.SelectedIndex < 0) return;
            SliceOptions value;
            try { value = ReadBaseSliceSettings(); }
            catch (ArgumentException) { return; } // Do not persist a partly entered number.
            int brimDraft;
            if (!Int32.TryParse(brimWidth.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out brimDraft) || brimDraft < 1 || brimDraft > 20) brimDraft = 5;
            int supportDraft;
            if (!Int32.TryParse(supportAngle.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out supportDraft) || supportDraft < 1 || supportDraft > 89) supportDraft = 30;
            if (!printProfiles.Update(SelectedMaterial, sliceQuality.SelectedIndex, value, plateSupports.IsChecked == true, brimDraft, supportDraft))
                SetFooter("Could not save your preset. Check that the app’s Data folder is writable.");
        }

        private void CountSavedSlice(string key)
        {
            slicedProfileKey = key;
            if (!printProfiles.Count(key, false)) Log("Could not save slice usage.");
            presetUsage.Text = printProfiles.Usage();
        }

        private void ObservePresetPrint(PrintJobSnapshot job)
        {
            if (job.Source != PrintJobSource.Usb || job.SessionId != countedUsbSession) return;
            if (job.Phase == PrintJobPhase.Completed || job.Phase == PrintJobPhase.Canceled ||
                job.Phase == PrintJobPhase.Interrupted)
            {
                if (job.Phase == PrintJobPhase.Completed && job.CompletionConfirmed && countedUsbProfile != null)
                {
                    if (!printProfiles.Count(countedUsbProfile, true)) Log("Could not save USB completion usage.");
                    presetUsage.Text = printProfiles.Usage();
                }
                countedUsbSession = countedUsbProfile = null;
            }
        }

        private void UpdateEffectiveSettings()
        {
            UpdateMaterialSummary();
            try
            {
                effectiveSettings.Text = slicer.DescribeSettings(ReadSliceSettings()) +
                    (ecoFilament.IsChecked == true ? "\nEco on for this slice only: inside fill capped at 8%." : "");
                presetUsage.Text = printProfiles.Usage();
            }
            catch (ArgumentException ex) { effectiveSettings.Text = ex.Message; }
            catch (InvalidOperationException ex) { effectiveSettings.Text = ex.Message; }
            catch (IOException ex) { effectiveSettings.Text = ex.Message; }
            catch (UnauthorizedAccessException ex) { effectiveSettings.Text = ex.Message; }
        }

        private void ApplyMaterialPreset()
        {
            string selected = material.SelectedItem as string;
            double? offset = FilamentOffset(selected);
            materialOffset.Text = offset.HasValue
                ? "Z-offset reference  " + offset.Value.ToString("0.00", CultureInfo.InvariantCulture) + " mm"
                : "Z offset uses your printer’s current setting.";
            materialOffset.ToolTip = "To change Z offset, use Z offset tuning under Printer & monitor while the printer is idle.";
            UpdateMaterialSummary();
            UpdateOffsetControls();
        }

        private static double? FilamentOffset(string filament)
        {
            if (filament == "PLA") return -1.78;
            if (filament == "PETG") return -1.79;
            return null;
        }

        private void UpdateMaterialSummary()
        {
            materialSummary.Text = "Nozzle  " + nozzle.Text + " °C   ·   Bed  " + bed.Text + " °C";
        }

        private void UpdateAdhesionControls()
        {
            brimWidth.IsEnabled = brim.IsChecked == true;
            supportAngle.IsEnabled = plateSupports.IsEnabled = supportChoice.SelectedIndex > 0;
        }

        private SliceOptions ReadSliceSettings()
        {
            var regular = ReadBaseSliceSettings();
            return ecoFilament.IsChecked == true ? FilamentEco.Apply(regular) : regular;
        }

        private SliceOptions ReadBaseSliceSettings()
        {
            bool useSupport = supportChoice.SelectedIndex > 0;
            bool useBrim = brim.IsChecked == true;
            return new SliceOptions
            {
                Material = material.SelectedItem as string,
                Nozzle = ReadInt(nozzle.Text, 170, 260, "Nozzle temperature"),
                Bed = ReadInt(bed.Text, 0, 100, "Bed temperature"),
                LayerHeight = ReadDouble(layer.Text, .08, .32, "Layer height"),
                Infill = ReadInt(infill.Text, 0, 100, "Inside fill"),
                InfillPattern = new[] { "zig-zag", "grid", "gyroid" }[fillPattern.SelectedIndex],
                WallCount = ReadInt(walls.Text, 1, 10, "Wall count"),
                TopLayers = ReadInt(topLayers.Text, 0, 20, "Solid top layers"),
                BottomLayers = ReadInt(bottomLayers.Text, 0, 20, "Solid bottom layers"),
                BrimWidth = useBrim ? ReadInt(brimWidth.Text, 1, 20, "Brim width") : 0,
                Supports = useSupport,
                TreeSupports = supportChoice.SelectedIndex == 2,
                PlateSupports = useSupport && plateSupports.IsChecked == true,
                SupportAngle = useSupport ? ReadInt(supportAngle.Text, 1, 89, "Support threshold angle") : 30,
                FirstLayerSpeed = ReadInt(firstLayerSpeed.Text, 5, 100, "First-layer speed"),
                OuterWallSpeed = ReadInt(outerWallSpeed.Text, 5, 250, "Outside-wall speed"),
                InnerWallSpeed = ReadInt(innerWallSpeed.Text, 5, 250, "Inside-wall speed"),
                InfillSpeed = ReadInt(infillSpeed.Text, 5, 250, "Inside-fill speed"),
                TravelSpeed = ReadInt(travelSpeed.Text, 5, 250, "Travel speed"),
                Acceleration = ReadInt(acceleration.Text, 100, 2500, "Print acceleration"),
                OuterWallAcceleration = ReadInt(outerAcceleration.Text, 100, 2500, "Outside-wall acceleration"),
                InnerWallAcceleration = ReadInt(innerAcceleration.Text, 100, 2500, "Inside-wall acceleration"),
                TravelAcceleration = ReadInt(travelAcceleration.Text, 100, 2500, "Travel acceleration")
            };
        }

        private async Task OpenFullSlicerAsync()
        {
            if (loading || slicing || model == null || slicer.EnginePath == null) return;
            await ApplyTransformAsync();
            if (model == null) return;
            try
            {
                Process.Start(new ProcessStartInfo(slicer.EnginePath, "\"" + model.Path + "\"")
                {
                    UseShellExecute = false
                });
            }
            catch (System.ComponentModel.Win32Exception ex) { Fail(ex); }
            catch (InvalidOperationException ex) { Fail(ex); }
        }
    }
}
