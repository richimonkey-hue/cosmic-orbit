namespace PrintDesk
{
    internal sealed class QualityPreset
    {
        internal static readonly QualityPreset[] All =
        {
            new QualityPreset("Standard · 0.20 mm", .20, 30, 60, 90, 120, 150, 2500, 1000, 2000, 2500),
            new QualityPreset("Fine · 0.12 mm", .12, 25, 40, 65, 90, 150, 1600, 650, 1200, 2000),
            new QualityPreset("Draft · 0.28 mm", .28, 25, 65, 95, 120, 150, 2500, 1000, 2000, 2500)
        };

        internal readonly string Label;
        private readonly SliceOptions defaults;

        private QualityPreset(string label, double height, int first, int outer, int inner,
            int infill, int travel, int acceleration, int outerAcceleration, int innerAcceleration,
            int travelAcceleration)
        {
            Label = label;
            defaults = new SliceOptions
            {
                LayerHeight = height, FirstLayerSpeed = first, OuterWallSpeed = outer,
                InnerWallSpeed = inner, InfillSpeed = infill, TravelSpeed = travel,
                Acceleration = acceleration, OuterWallAcceleration = outerAcceleration,
                InnerWallAcceleration = innerAcceleration, TravelAcceleration = travelAcceleration
            };
        }

        internal SliceOptions Settings(string material)
        {
            SliceOptions settings = defaults.Snapshot();
            settings.Material = material;
            settings.Nozzle = material == "PETG" ? 235 : material == "TPU" ? 220 : 205;
            settings.Bed = material == "PETG" ? 75 : material == "TPU" ? 50 : 60;
            return settings;
        }
    }
}