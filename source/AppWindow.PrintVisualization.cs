using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private PrintVisualization printVisual;
        private TextBlock printVisualStatus, printVisualHint;
        private TemperatureUpdate orbitTemperature;
        private Task<GcodePreview> selectedToolpathLoad;
        private long selectedToolpathLength;
        private DateTime selectedToolpathWriteTime;
        private PrintPlan currentPlan;
        private string visualizationSession;
        private DateTime orbitTemperatureUtc;

        private FrameworkElement PrintVisualizationPanel()
        {
            printVisual = new PrintVisualization { Height = 242, ToolTip = "Scroll to zoom the live toolpath. Double-click to reset." };
            printVisualStatus = Text("Printer offline", 14, Ink);
            printVisualHint = Text("", 11, Muted);
            printVisualHint.TextWrapping = TextWrapping.Wrap;
            return Stack(printVisual, Gap(7), printVisualStatus, printVisualHint, Gap(14));
        }

        private bool ToolpathMatchesSelection(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists && file.Length == selectedToolpathLength &&
                    file.LastWriteTimeUtc == selectedToolpathWriteTime;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private async void AttachPrintPlan(Task<GcodePreview> load, string session)
        {
            visualizationSession = session;
            currentPlan = null;
            RenderPrintProgress();
            if (load == null || String.IsNullOrEmpty(session)) return;

            try
            {
                var preview = await load;
                var plan = await Task.Run(() => PrintPlan.Build(preview));
                if (visualizationSession != session || plan == null) return;
                currentPlan = plan;
                RenderPrintProgress();
            }
            catch (Exception ex) { Log("Print visualization unavailable: " + ex.Message); }
        }

        private void RenderPrintVisualization(PrintProgressView view)
        {
            bool connected = printer.Connected;
            string status = printer.Status;
            bool fault = status.StartsWith("Connection fault", StringComparison.Ordinal) ||
                status.StartsWith("Stop requested", StringComparison.Ordinal) ||
                status.StartsWith("Stop not delivered", StringComparison.Ordinal);
            bool fresh = DateTime.UtcNow - orbitTemperatureUtc < TimeSpan.FromSeconds(30);
            string state = PrintVisualization.State(progressDemo ? new PrintProgressView() : view,
                connected, fault, fresh ? orbitTemperature : null);
            bool matched = view.Source == PrintJobSource.Usb &&
                currentPlan != null && view.SessionId == visualizationSession &&
                view.TotalUnits == currentPlan.TotalCommands;
            bool preview = matched && (connected || fault || progressDemo);
            int revealed = preview ? currentPlan.RevealedBands(view.CompletedUnits) : 0;
            string partial = preview ? currentPlan.PartialPath(revealed, view.CompletedUnits) : "";

            printVisual.Update(preview ? currentPlan : null, revealed, partial, progressDemo ? "printing" : state);
            string label = PrintVisualization.Label(state);
            string hint = preview ? "Sampled toolpath · follows acknowledged G-code. Buffered moves may still be in motion."
                : view.Source == PrintJobSource.StorageCard && connected ? "Storage-card job · model geometry is unavailable over USB."
                : view.Source == PrintJobSource.Usb && connected ? "Live status · model preview unavailable."
                : "The active USB job’s toolpath appears here when it is available.";
            printVisualStatus.Text = progressDemo ? "Interface preview" : label;
            printVisualHint.Text = hint;
        }
    }

    internal sealed class PrintPlan
    {
        private const int MaximumSegments = 3200;
        private const int MaximumBands = 64;
        internal readonly int TotalCommands;
        internal readonly string[] Paths;
        internal readonly Geometry[] Geometry;
        private readonly int[][] commands, pathOffsets;

        private PrintPlan(int total, string[] paths, Geometry[] geometry, int[][] commands, int[][] pathOffsets)
        {
            TotalCommands = total;
            Paths = paths;
            Geometry = geometry;
            this.commands = commands;
            this.pathOffsets = pathOffsets;
        }

        internal int RevealedBands(long completed)
        {
            int count = 0;
            while (count < commands.Length && commands[count][commands[count].Length - 1] <= completed) count++;
            return count;
        }

        internal string PartialPath(int band, long completed)
        {
            if (band >= commands.Length) return "";
            int offset = 0;
            for (int i = 0; i < commands[band].Length && commands[band][i] <= completed; i++)
                offset = pathOffsets[band][i];
            return offset == 0 ? "" : Paths[band].Substring(0, offset);
        }

        internal static PrintPlan Build(GcodePreview preview)
        {
            int count = preview.Layers.Sum(layer =>
                layer.Segments.Count(segment => segment.Command >= preview.FirstObjectCommand));
            if (count == 0 || preview.TotalCommands == 0) return null;

            int stride = (count + MaximumSegments - 1) / MaximumSegments;
            int bandSize = (preview.TotalCommands + MaximumBands - 1) / MaximumBands;
            int index = 0;
            var points = new List<Tuple<int, Point, Point>>(Math.Min(count, MaximumSegments));
            double minX = Double.PositiveInfinity, minY = Double.PositiveInfinity;
            double maxX = Double.NegativeInfinity, maxY = Double.NegativeInfinity;
            foreach (var layer in preview.Layers)
            foreach (var segment in layer.Segments)
            {
                if (segment.Command < preview.FirstObjectCommand) continue;
                Point start = Project(segment.X1, segment.Y1, layer.Z);
                Point end = Project(segment.X2, segment.Y2, layer.Z);
                minX = Math.Min(minX, Math.Min(start.X, end.X));
                minY = Math.Min(minY, Math.Min(start.Y, end.Y));
                maxX = Math.Max(maxX, Math.Max(start.X, end.X));
                maxY = Math.Max(maxY, Math.Max(start.Y, end.Y));
                if (index++ % stride == 0) points.Add(Tuple.Create(segment.Command, start, end));
            }

            double scale = Math.Min(296 / Math.Max(1, maxX - minX), 143 / Math.Max(1, maxY - minY));
            double offsetX = 240 - (maxX + minX) * scale / 2;
            double offsetY = 102 - (maxY + minY) * scale / 2;
            var paths = new List<string>();
            var geometry = new List<Geometry>();
            var commandBands = new List<int[]>();
            var offsetBands = new List<int[]>();
            foreach (var band in points.GroupBy(segment => (segment.Item1 - 1) / bandSize).OrderBy(group => group.Key))
            {
                var path = new StringBuilder();
                var commands = new List<int>();
                var offsets = new List<int>();
                foreach (var segment in band.OrderBy(segment => segment.Item1))
                {
                    path.AppendFormat(CultureInfo.InvariantCulture, "M{0:F1},{1:F1}L{2:F1},{3:F1}",
                        segment.Item2.X * scale + offsetX, segment.Item2.Y * scale + offsetY,
                        segment.Item3.X * scale + offsetX, segment.Item3.Y * scale + offsetY);
                    commands.Add(segment.Item1);
                    offsets.Add(path.Length);
                }
                string data = path.ToString();
                Geometry shape = System.Windows.Media.Geometry.Parse(data);
                shape.Freeze();
                paths.Add(data);
                geometry.Add(shape);
                commandBands.Add(commands.ToArray());
                offsetBands.Add(offsets.ToArray());
            }
            return new PrintPlan(preview.TotalCommands, paths.ToArray(), geometry.ToArray(), commandBands.ToArray(), offsetBands.ToArray());
        }

        private static Point Project(double x, double y, double z)
        {
            return new Point((x - y) * .866, (x + y) * .37 - z * .93);
        }
    }

    internal sealed class PrintVisualization : FrameworkElement
    {
        private static readonly Brush Background = AppWindow.ColorBrush("#080D25");
        private static readonly Brush Stars = AppWindow.ColorBrush("#697AAB");
        private static readonly Brush Glow = CreateGlow();
        private static readonly Brush PlatformFill = AppWindow.ColorBrush("#101A36");
        private static readonly Pen Platform = new Pen(AppWindow.ColorBrush("#536D9E"), 1.1);
        private static readonly Pen Grid = new Pen(AppWindow.ColorBrush("#263A64"), .65);
        private static readonly Pen Planned = new Pen(AppWindow.ColorBrush("#52638E"), .62);
        private PrintPlan plan;
        private int revealed;
        private string partialPath = "";
        private Geometry partialGeometry;
        private string state = "offline";
        private double seconds;
        private double zoom = 1;

        internal PrintVisualization()
        {
            Focusable = true;
            Cursor = Cursors.SizeAll;
            MouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                zoom = Math.Max(.72, Math.Min(1.8, zoom * (e.Delta > 0 ? 1.1 : .91)));
                InvalidateVisual();
                e.Handled = true;
            };
            MouseDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
                {
                    zoom = 1;
                    InvalidateVisual();
                    e.Handled = true;
                }
            };
        }

        internal static string State(PrintProgressView job, bool connected, bool fault, TemperatureUpdate temperature)
        {
            if (fault) return "fault";
            if (!connected) return "offline";
            switch (job.Phase)
            {
                case PrintJobPhase.Interrupted: return job.EndConfirmed ? "ended" : "fault";
                case PrintJobPhase.Canceled: return "canceled";
                case PrintJobPhase.Paused: return "paused";
                case PrintJobPhase.Completed:
                    return job.CompletionConfirmed && job.EndConfirmed ? "success" : "ended";
                case PrintJobPhase.Finishing: return "finishing";
            }

            if ((job.Phase == PrintJobPhase.Idle || job.Phase == PrintJobPhase.Starting ||
                (job.Phase == PrintJobPhase.Printing && (!job.Percent.HasValue || job.Percent.Value < 1))) &&
                temperature != null && (temperature.NozzleTarget - temperature.Nozzle >= 5 ||
                    temperature.BedTarget - temperature.Bed >= 3))
                return "heating";

            if (job.Phase == PrintJobPhase.Printing) return "printing";
            return job.Phase == PrintJobPhase.Starting ? "starting" : "idle";
        }

        internal static string Label(string state)
        {
            switch (state)
            {
                case "success": return "Print complete";
                case "fault": return "Printer fault or print interrupted";
                case "ended": return "Print ended · completion unconfirmed";
                case "canceled": return "Print canceled";
                case "offline": return "Printer offline";
                case "heating": return "Heating to target";
                default: return Char.ToUpperInvariant(state[0]) + state.Substring(1);
            }
        }

        internal void Update(PrintPlan nextPlan, int nextRevealed, string nextPartial, string nextState)
        {
            if (plan == nextPlan && revealed == nextRevealed && state == nextState && partialPath == nextPartial) return;
            if (partialPath != nextPartial)
            {
                partialPath = nextPartial;
                partialGeometry = nextPartial.Length == 0 ? null : Geometry.Parse(nextPartial);
            }
            plan = nextPlan;
            revealed = nextRevealed;
            state = nextState;
            InvalidateVisual();
        }

        internal void Animate(double elapsed)
        {
            seconds = elapsed;
            if (state == "printing" || state == "heating" || state == "finishing") InvalidateVisual();
        }

        internal static Brush StateAccent(string state)
        {
            return AppWindow.ColorBrush(state == "success" ? "#91F2C5" :
                state == "fault" || state == "canceled" ? "#FF879B" :
                state == "paused" ? "#C2ADFF" : state == "heating" ? "#FFC596" : "#9BE8FF");
        }

        private static Brush CreateGlow()
        {
            var glow = new RadialGradientBrush(Color.FromArgb(150, 79, 84, 176), Color.FromArgb(0, 79, 84, 176));
            glow.Freeze();
            return glow;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double scale = Math.Min(ActualWidth / 480, ActualHeight / 242) * zoom;
            if (scale <= 0) return;
            dc.DrawRoundedRectangle(Background, null, new Rect(RenderSize), 14, 14);
            dc.DrawEllipse(Glow, null, new Point(ActualWidth / 2, ActualHeight * .52), ActualWidth * .46, ActualHeight * .49);
            dc.PushTransform(new TranslateTransform((ActualWidth - 480 * scale) / 2, (ActualHeight - 242 * scale) / 2));
            dc.PushTransform(new ScaleTransform(scale, scale));
            for (int i = 0; i < 28; i++)
                dc.DrawEllipse(Stars, null, new Point(12 + ((i * 83) % 455), 12 + ((i * 47) % 210)),
                    i % 5 == 0 ? 1.2 : .6, i % 5 == 0 ? 1.2 : .6);
            DrawBuildPlate(dc);
            if (plan != null)
            {
                var material = new Pen(StateAccent(state), .87);
                var halo = new Pen(StateAccent(state), 3.4);
                dc.PushOpacity(.19);
                for (int i = 0; i < revealed; i++) dc.DrawGeometry(null, halo, plan.Geometry[i]);
                dc.Pop();
                for (int i = 0; i < plan.Geometry.Length; i++)
                    dc.DrawGeometry(null, i < revealed ? material : Planned, plan.Geometry[i]);
                if (partialGeometry != null) dc.DrawGeometry(null, material, partialGeometry);
            }
            if (state == "heating" || (plan != null && (state == "printing" || state == "finishing")))
            {
                dc.PushOpacity(.2 + .18 * Math.Sin(seconds * 2));
                dc.DrawEllipse(null, new Pen(StateAccent(state), 2), new Point(240, 192), 156, 25);
                dc.Pop();
            }
            dc.Pop();
            dc.Pop();
        }

        private static void DrawBuildPlate(DrawingContext dc)
        {
            var back = new Point(240, 106);
            var right = new Point(391, 165);
            var front = new Point(240, 224);
            var left = new Point(89, 165);
            var plate = new StreamGeometry();
            using (var context = plate.Open())
            {
                context.BeginFigure(back, true, true);
                context.LineTo(right, true, false);
                context.LineTo(front, true, false);
                context.LineTo(left, true, false);
            }
            plate.Freeze();
            dc.DrawGeometry(PlatformFill, Platform, plate);
            for (int i = 1; i < 7; i++)
            {
                double t = i / 7.0;
                dc.DrawLine(Grid, Between(left, back, t), Between(front, right, t));
                dc.DrawLine(Grid, Between(back, right, t), Between(left, front, t));
            }
            dc.DrawEllipse(null, new Pen(AppWindow.ColorBrush("#559BE8FF"), 1.1),
                new Point(240, 165), 18, 7);
        }

        private static Point Between(Point a, Point b, double amount)
        {
            return new Point(a.X + (b.X - a.X) * amount, a.Y + (b.Y - a.Y) * amount);
        }
    }
}
