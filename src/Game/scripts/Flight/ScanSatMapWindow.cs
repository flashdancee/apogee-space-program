using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Science;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// SCANsat live orbital planetary mapping window:
/// Renders the scanned 36x18 equirectangular Altimetry or Biome coverage grid as a crisp heatmap
/// with a live sub-satellite reticle and coverage percentage.
/// </summary>
public partial class ScanSatMapWindow : PanelContainer
{
    private TextureRect _mapTextureRect = null!;
    private Label _headerLabel = null!;
    private Label _footerLabel = null!;
    private ScanType _displayMode = ScanType.Altimetry;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(316, 224);
        var sb = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.07f, 0.12f, 0.92f),
            BorderColor = new Color(0.28f, 0.72f, 0.92f, 0.75f),
            BorderWidthLeft = 2, BorderWidthRight = 2, BorderWidthTop = 2, BorderWidthBottom = 2,
            CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6,
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 6, ContentMarginBottom = 6
        };
        AddThemeStyleboxOverride("panel", sb);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 4);
        AddChild(vbox);

        var topRow = new HBoxContainer();
        _headerLabel = new Label { Text = "SCANSAT MAP", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _headerLabel.AddThemeFontSizeOverride("font_size", 12);
        _headerLabel.AddThemeColorOverride("font_color", new Color(0.55f, 0.92f, 1.0f));
        topRow.AddChild(_headerLabel);

        var altBtn = new Button { Text = "Alt" };
        altBtn.AddThemeFontSizeOverride("font_size", 10);
        altBtn.Pressed += () => _displayMode = ScanType.Altimetry;
        topRow.AddChild(altBtn);

        var bioBtn = new Button { Text = "Bio" };
        bioBtn.AddThemeFontSizeOverride("font_size", 10);
        bioBtn.Pressed += () => _displayMode = ScanType.Biome;
        topRow.AddChild(bioBtn);

        var closeBtn = new Button { Text = "✕" };
        closeBtn.AddThemeFontSizeOverride("font_size", 10);
        closeBtn.Pressed += () => Visible = false;
        topRow.AddChild(closeBtn);
        vbox.AddChild(topRow);

        _mapTextureRect = new TextureRect
        {
            CustomMinimumSize = new Vector2(288, 144),
            StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = CanvasItem.TextureFilterEnum.Nearest
        };
        vbox.AddChild(_mapTextureRect);

        _footerLabel = new Label { Text = "Polar orbit (25-650 km) sweeps full planet" };
        _footerLabel.AddThemeFontSizeOverride("font_size", 10);
        _footerLabel.AddThemeColorOverride("font_color", new Color(0.75f, 0.85f, 0.92f));
        vbox.AddChild(_footerLabel);
    }

    public void RefreshMap(ScanSatMapper mapper, CelestialBody body, Vector3d vesselPosInertial, double ut)
    {
        if (!Visible) return;

        var grid = mapper.GetOrCreateGrid(body.Id, _displayMode);
        var img = Image.CreateEmpty(BodyScanGrid.Width, BodyScanGrid.Height, false, Image.Format.Rgb8);

        for (int y = 0; y < BodyScanGrid.Height; y++)
        {
            for (int x = 0; x < BodyScanGrid.Width; x++)
            {
                int idx = y * BodyScanGrid.Width + x;
                int imgY = BodyScanGrid.Height - 1 - y; // North at top
                if (!grid.ScannedCells[idx])
                {
                    // Unscanned dark radar static
                    img.SetPixel(x, imgY, (x + y) % 2 == 0 ? new Color(0.06f, 0.08f, 0.11f) : new Color(0.08f, 0.10f, 0.14f));
                    continue;
                }

                if (_displayMode == ScanType.Altimetry)
                {
                    double h = grid.SampledElevation[idx];
                    if (body.HasOcean && h <= 1.0)
                    {
                        img.SetPixel(x, imgY, new Color(0.08f, 0.28f, 0.65f));
                    }
                    else
                    {
                        float t = Mathf.Clamp((float)(h / System.Math.Max(1.0, body.TerrainHeightScaleMeters)), 0f, 1f);
                        Color col = t < 0.5f
                            ? new Color(0.18f, 0.68f, 0.34f).Lerp(new Color(0.88f, 0.78f, 0.24f), t * 2f)
                            : new Color(0.88f, 0.78f, 0.24f).Lerp(new Color(0.92f, 0.30f, 0.22f), (t - 0.5f) * 2f);
                        img.SetPixel(x, imgY, col);
                    }
                }
                else
                {
                    Color bCol = grid.SampledBiome[idx] switch
                    {
                        "LaunchPad" => new Color(1.0f, 0.90f, 0.20f),
                        "Shores" => new Color(0.92f, 0.80f, 0.45f),
                        "Ocean" => new Color(0.10f, 0.34f, 0.78f),
                        "Grasslands" => new Color(0.24f, 0.76f, 0.38f),
                        "Highlands" => new Color(0.68f, 0.44f, 0.26f),
                        "Craters" => new Color(0.55f, 0.58f, 0.66f),
                        _ => new Color(0.55f, 0.72f, 0.80f)
                    };
                    img.SetPixel(x, imgY, bCol);
                }
            }
        }

        // Draw blinking white sub-satellite reticle
        Vector3d dir = body.RotateToBodyFixed(vesselPosInertial.Normalized, ut).Normalized;
        double lat = System.Math.Asin(System.Math.Clamp(dir.Y, -1.0, 1.0));
        double lon = System.Math.Atan2(dir.Z, dir.X);
        int sx = ((int)System.Math.Floor(((lon + System.Math.PI) / (2.0 * System.Math.PI)) * BodyScanGrid.Width) % BodyScanGrid.Width + BodyScanGrid.Width) % BodyScanGrid.Width;
        int sy = BodyScanGrid.Height - 1 - System.Math.Clamp((int)System.Math.Floor(((lat + 0.5 * System.Math.PI) / System.Math.PI) * BodyScanGrid.Height), 0, BodyScanGrid.Height - 1);
        img.SetPixel(sx, sy, Colors.White);

        _mapTextureRect.Texture = ImageTexture.CreateFromImage(img);
        _headerLabel.Text = $"SCANSAT: {body.Name} ({_displayMode}) — {grid.CoveragePercent:F1}%";
        _footerLabel.Text = $"Milestones (25/50/75/100%): {grid.ClaimedMilestones.Count}/4 claimed";
    }
}
