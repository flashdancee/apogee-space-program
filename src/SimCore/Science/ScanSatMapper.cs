using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;

namespace Apogee.SimCore.Science;

public enum ScanType
{
    None,
    Altimetry,
    Biome
}

public sealed record ScanMilestoneReward(
    string BodyId,
    string BodyName,
    ScanType ScanType,
    int PercentThreshold,
    double ScienceReward);

public sealed class BodyScanGrid
{
    public const int Width = 36;  // 10 deg longitude bins
    public const int Height = 18; // 10 deg latitude bins

    public string BodyId { get; }
    public ScanType Type { get; }
    public bool[] ScannedCells { get; } = new bool[Width * Height];
    public double[] SampledElevation { get; } = new double[Width * Height];
    public string[] SampledBiome { get; } = new string[Width * Height];
    public HashSet<int> ClaimedMilestones { get; } = [];

    public BodyScanGrid(string bodyId, ScanType type)
    {
        BodyId = bodyId;
        Type = type;
    }

    public double CoverageFraction =>
        ScannedCells.Count(c => c) / (double)(Width * Height);

    public double CoveragePercent => CoverageFraction * 100.0;
}

/// <summary>
/// SCANsat mod equivalent:
/// Tracks orbital Radar Altimetry and Multispectral Biome scanning coverage across every body,
/// paints persistent topographic/biome heatmaps as probes sweep polar orbits,
/// and awards milestone Science at 25%, 50%, 75%, and 100% map completion.
/// </summary>
public sealed class ScanSatMapper
{
    private readonly Dictionary<string, BodyScanGrid> _grids = new(StringComparer.OrdinalIgnoreCase);

    public BodyScanGrid GetOrCreateGrid(string bodyId, ScanType type)
    {
        string key = $"{bodyId}:{type}";
        if (!_grids.TryGetValue(key, out var grid))
        {
            grid = new BodyScanGrid(bodyId, type);
            _grids[key] = grid;
        }
        return grid;
    }

    public double GetCoveragePercent(string bodyId, ScanType type)
    {
        string key = $"{bodyId}:{type}";
        return _grids.TryGetValue(key, out var grid) ? grid.CoveragePercent : 0.0;
    }

    public IEnumerable<BodyScanGrid> AllGrids => _grids.Values;

    /// <summary>
    /// Sweeps a scanner footprint around the vessel's sub-satellite ground track when orbiting inside
    /// operational altitude bounds (25 km – 650 km), returning any newly earned Science milestones.
    /// </summary>
    public List<ScanMilestoneReward> SampleOrbitSwath(
        CelestialBody body,
        Vector3d vesselPosInertial,
        double ut,
        ScanType scanType)
    {
        var rewards = new List<ScanMilestoneReward>();
        if (scanType == ScanType.None)
            return rewards;

        double altAsl = body.GetAltitudeAboveSeaLevel(vesselPosInertial);
        if (altAsl < 20_000.0 || altAsl > 900_000.0)
            return rewards;

        var grid = GetOrCreateGrid(body.Id, scanType);
        Vector3d bodyDir = body.RotateToBodyFixed(vesselPosInertial.Normalized, ut).Normalized;

        double lat = System.Math.Asin(System.Math.Clamp(bodyDir.Y, -1.0, 1.0)); // -pi/2 .. +pi/2
        double lon = System.Math.Atan2(bodyDir.Z, bodyDir.X);                  // -pi .. +pi

        int centerX = (int)System.Math.Floor(((lon + System.Math.PI) / (2.0 * System.Math.PI)) * BodyScanGrid.Width);
        int centerY = (int)System.Math.Floor(((lat + 0.5 * System.Math.PI) / System.Math.PI) * BodyScanGrid.Height);
        centerX = ((centerX % BodyScanGrid.Width) + BodyScanGrid.Width) % BodyScanGrid.Width;
        centerY = System.Math.Clamp(centerY, 0, BodyScanGrid.Height - 1);

        // Swath radius scales cleanly with orbital altitude (1..3 grid cells)
        int swath = altAsl > 160_000.0 ? 2 : 1;

        for (int dy = -swath; dy <= swath; dy++)
        {
            int cy = centerY + dy;
            if (cy < 0 || cy >= BodyScanGrid.Height) continue;
            for (int dx = -swath; dx <= swath; dx++)
            {
                int cx = ((centerX + dx) % BodyScanGrid.Width + BodyScanGrid.Width) % BodyScanGrid.Width;
                int idx = cy * BodyScanGrid.Width + cx;
                if (grid.ScannedCells[idx]) continue;

                // Sample exact cell center direction for accurate topographic/biome map
                double cellLon = ((cx + 0.5) / BodyScanGrid.Width) * 2.0 * System.Math.PI - System.Math.PI;
                double cellLat = ((cy + 0.5) / BodyScanGrid.Height) * System.Math.PI - 0.5 * System.Math.PI;
                Vector3d cellDir = new(
                    System.Math.Cos(cellLat) * System.Math.Cos(cellLon),
                    System.Math.Sin(cellLat),
                    System.Math.Cos(cellLat) * System.Math.Sin(cellLon));

                grid.ScannedCells[idx] = true;
                grid.SampledElevation[idx] = body.SampleTerrainHeightMeters(cellDir);
                grid.SampledBiome[idx] = ScienceLedger.ClassifyBiome(body, body.RotateToInertial(cellDir * body.RadiusMeters, ut), ut);
            }
        }

        double pct = grid.CoveragePercent;
        int[] milestones = [25, 50, 75, 100];
        double bodyMult = body.IsHomeworld ? 1.0 : body.ScienceMultiplierSpaceLow;
        foreach (int thresh in milestones)
        {
            if (pct >= thresh - 0.01 && grid.ClaimedMilestones.Add(thresh))
            {
                double baseSci = thresh switch { 25 => 5.0, 50 => 8.0, 75 => 12.0, _ => 20.0 };
                rewards.Add(new ScanMilestoneReward(
                    body.Id,
                    body.Name,
                    scanType,
                    thresh,
                    System.Math.Round(baseSci * bodyMult, 1)));
            }
        }

        return rewards;
    }

    public Dictionary<string, string> ExportBitmasks()
    {
        var result = new Dictionary<string, string>();
        foreach (var (k, grid) in _grids)
        {
            char[] chars = new char[grid.ScannedCells.Length];
            for (int i = 0; i < grid.ScannedCells.Length; i++)
                chars[i] = grid.ScannedCells[i] ? '1' : '0';
            result[k] = new string(chars);
        }
        return result;
    }

    public void RestoreBitmasks(Dictionary<string, string>? saved, SolarSystem system)
    {
        _grids.Clear();
        if (saved is null) return;

        foreach (var (key, bits) in saved)
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !Enum.TryParse<ScanType>(parts[1], out var st))
                continue;
            var grid = GetOrCreateGrid(parts[0], st);
            bool hasBody = system.TryGetBody(parts[0], out var body);
            int len = System.Math.Min(bits.Length, grid.ScannedCells.Length);
            for (int i = 0; i < len; i++)
            {
                if (bits[i] == '1')
                {
                    grid.ScannedCells[i] = true;
                    if (hasBody && body is not null)
                    {
                        int cx = i % BodyScanGrid.Width;
                        int cy = i / BodyScanGrid.Width;
                        double cellLon = ((cx + 0.5) / BodyScanGrid.Width) * 2.0 * System.Math.PI - System.Math.PI;
                        double cellLat = ((cy + 0.5) / BodyScanGrid.Height) * System.Math.PI - 0.5 * System.Math.PI;
                        Vector3d cellDir = new(
                            System.Math.Cos(cellLat) * System.Math.Cos(cellLon),
                            System.Math.Sin(cellLat),
                            System.Math.Cos(cellLat) * System.Math.Sin(cellLon));
                        grid.SampledElevation[i] = body.SampleTerrainHeightMeters(cellDir);
                        grid.SampledBiome[i] = ScienceLedger.ClassifyBiome(body, cellDir * body.RadiusMeters, 0.0);
                    }
                }
            }

            double pct = grid.CoveragePercent;
            foreach (int thresh in new[] { 25, 50, 75, 100 })
            {
                if (pct >= thresh - 0.01)
                    grid.ClaimedMilestones.Add(thresh);
            }
        }
    }
}
