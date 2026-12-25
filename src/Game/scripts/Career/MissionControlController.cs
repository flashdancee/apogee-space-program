using Apogee.Game.Autoload;
using Godot;

namespace Apogee.Game.Career;

/// <summary>
/// Unified Space Center Administration screen featuring:
/// - R&D Tech Tree (unlock 8 progressive technology tiers using Science)
/// - Mission Control Contracts (Active, Available, and Completed missions with Funds/Science payouts)
/// - Astronaut Crew Complex & Persistent Planted Flags ledger
/// </summary>
public partial class MissionControlController : Control
{
    private Label _headerStats = null!;
    private VBoxContainer _techList = null!;
    private VBoxContainer _contractList = null!;
    private VBoxContainer _crewList = null!;

    public override void _Ready()
    {
        BuildUi();
        RefreshAll();
    }

    private void BuildUi()
    {
        var bg = new ColorRect
        {
            Color = new Color(0.05f, 0.07f, 0.12f),
            AnchorRight = 1f,
            AnchorBottom = 1f
        };
        AddChild(bg);

        var rootVBox = new VBoxContainer
        {
            AnchorRight = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 20,
            OffsetTop = 16,
            OffsetRight = -20,
            OffsetBottom = -16
        };
        rootVBox.AddThemeConstantOverride("separation", 12);
        AddChild(rootVBox);

        // Top navigation bar
        var topBar = new HBoxContainer();
        topBar.AddThemeConstantOverride("separation", 12);
        rootVBox.AddChild(topBar);

        AddBtn(topBar, "← Main Menu", () => GameSession.Instance.GoToMainMenu());
        AddBtn(topBar, "VAB (Rockets)", () => GameSession.Instance.GoToVab(false));
        AddBtn(topBar, "SPH (Spaceplanes)", () => GameSession.Instance.GoToVab(true));

        var modeToggle = new CheckButton
        {
            Text = "Sandbox Mode (All Parts Unlocked)",
            ButtonPressed = GameSession.Instance.IsSandboxMode
        };
        modeToggle.Toggled += on =>
        {
            GameSession.Instance.IsSandboxMode = on;
            RefreshAll();
        };
        topBar.AddChild(modeToggle);

        topBar.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _headerStats = new Label { Text = "Funds: $50,000  |  Science: 20.0" };
        _headerStats.AddThemeFontSizeOverride("font_size", 18);
        _headerStats.AddThemeColorOverride("font_color", new Color(0.55f, 0.96f, 0.65f));
        topBar.AddChild(_headerStats);

        rootVBox.AddChild(new HSeparator());

        // Three-column body
        var cols = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        cols.AddThemeConstantOverride("separation", 16);
        rootVBox.AddChild(cols);

        _techList = CreateColumn(cols, "R&D TECH TREE");
        _contractList = CreateColumn(cols, "MISSION CONTROL CONTRACTS");
        _crewList = CreateColumn(cols, "ASTRONAUT COMPLEX & FLAGS");
    }

    private void RefreshAll()
    {
        var session = GameSession.Instance;
        string mode = session.IsSandboxMode ? "SANDBOX" : "CAREER";
        _headerStats.Text = $"[{mode}]  Funds: ${session.Funds:N0}   |   Science: {session.SpendableScience:F1} pts";

        // 1. Tech Tree Nodes
        Clear(_techList);
        foreach (var node in session.TechTree.Nodes.OrderBy(n => n.Tier).ThenBy(n => n.ScienceCost))
        {
            bool unlocked = session.TechTree.IsNodeUnlocked(node.Id);
            bool canUnlock = session.TechTree.CanUnlockNode(node.Id, session.SpendableScience);
            string capturedId = node.Id;

            var card = CreateCard(unlocked
                ? new Color(0.10f, 0.24f, 0.16f, 0.92f)
                : canUnlock
                    ? new Color(0.12f, 0.20f, 0.34f, 0.92f)
                    : new Color(0.08f, 0.10f, 0.14f, 0.85f));
            var v = new VBoxContainer();
            card.AddChild(v);

            var title = new Label
            {
                Text = $"[Tier {node.Tier}] {node.Name}  —  {(unlocked ? "UNLOCKED ✓" : $"{node.ScienceCost:F0} Sci")}",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            title.AddThemeFontSizeOverride("font_size", 14);
            v.AddChild(title);

            var desc = new Label
            {
                Text = $"{node.Description}\nParts: {string.Join(", ", node.UnlockedPartIds)}",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            desc.AddThemeFontSizeOverride("font_size", 12);
            desc.AddThemeColorOverride("font_color", new Color(0.78f, 0.84f, 0.92f));
            v.AddChild(desc);

            if (!unlocked)
            {
                var btn = new Button
                {
                    Text = canUnlock ? $"Research ({node.ScienceCost:F0} Sci)" : "Locked (Need Prereq / Science)",
                    Disabled = !canUnlock
                };
                btn.Pressed += () =>
                {
                    session.TryUnlockTechNode(capturedId);
                    RefreshAll();
                };
                v.AddChild(btn);
            }

            _techList.AddChild(card);
        }

        // 2. Contracts
        Clear(_contractList);
        foreach (var c in session.Contracts.ActiveContracts)
        {
            var card = CreateCard(new Color(0.12f, 0.17f, 0.28f, 0.92f));
            var lbl = new Label
            {
                Text = $"[ACTIVE] {c.Title}\n{c.Description}\nReward: +${c.RewardFunds:N0}  |  +{c.RewardScience:F0} Science",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 13);
            card.AddChild(lbl);
            _contractList.AddChild(card);
        }

        foreach (var c in session.Contracts.CompletedContracts)
        {
            var card = CreateCard(new Color(0.10f, 0.24f, 0.16f, 0.90f));
            var lbl = new Label
            {
                Text = $"[COMPLETED ✓] {c.Title}\nEarned: +${c.RewardFunds:N0}  |  +{c.RewardScience:F0} Science",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 13);
            card.AddChild(lbl);
            _contractList.AddChild(card);
        }

        // 3. Astronaut Roster & Flags
        Clear(_crewList);
        foreach (var astro in session.CrewRoster.Crew)
        {
            var card = CreateCard(new Color(0.10f, 0.14f, 0.22f, 0.90f));
            var lbl = new Label
            {
                Text = $"{astro.Name}  •  {astro.Role}\nLevel {astro.ExperienceLevel}  |  Missions: {astro.MissionsFlown}",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 13);
            card.AddChild(lbl);
            _crewList.AddChild(card);
        }

        var flagHdr = new Label { Text = $"\nPLANTED EXPEDITION FLAGS ({session.CrewRoster.PlantedFlags.Count})" };
        flagHdr.AddThemeFontSizeOverride("font_size", 14);
        _crewList.AddChild(flagHdr);

        if (session.CrewRoster.PlantedFlags.Count == 0)
        {
            var none = new Label { Text = "No flags planted yet. Land on Aurelia, Selene, or Mintaka, press V (EVA), and F (Plant Flag)!" };
            none.AutowrapMode = TextServer.AutowrapMode.Word;
            none.AddThemeFontSizeOverride("font_size", 12);
            _crewList.AddChild(none);
        }
        else
        {
            foreach (var f in session.CrewRoster.PlantedFlags)
            {
                var card = CreateCard(new Color(0.18f, 0.16f, 0.10f, 0.90f));
                var lbl = new Label
                {
                    Text = $"⚑ {f.PlaqueTitle} ({f.BodyName})\n\"{f.PlaqueText}\" — {f.AstronautName}",
                    AutowrapMode = TextServer.AutowrapMode.Word
                };
                lbl.AddThemeFontSizeOverride("font_size", 12);
                card.AddChild(lbl);
                _crewList.AddChild(card);
            }
        }
    }

    private static VBoxContainer CreateColumn(HBoxContainer parent, string title)
    {
        var panel = CreateCard(new Color(0.06f, 0.09f, 0.15f, 0.92f));
        panel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        panel.SizeFlagsVertical = SizeFlags.ExpandFill;
        parent.AddChild(panel);

        var outer = new VBoxContainer();
        outer.AddThemeConstantOverride("separation", 8);
        panel.AddChild(outer);

        var hdr = new Label { Text = title };
        hdr.AddThemeFontSizeOverride("font_size", 16);
        hdr.AddThemeColorOverride("font_color", new Color(0.68f, 0.84f, 1.0f));
        outer.AddChild(hdr);
        outer.AddChild(new HSeparator());

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        var inner = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        inner.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(inner);
        outer.AddChild(scroll);
        return inner;
    }

    private static PanelContainer CreateCard(Color bg)
    {
        var p = new PanelContainer();
        var sb = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = new Color(0.26f, 0.44f, 0.72f, 0.45f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        p.AddThemeStyleboxOverride("panel", sb);
        return p;
    }

    private static void Clear(Node container)
    {
        foreach (Node c in container.GetChildren())
            c.QueueFree();
    }

    private static void AddBtn(Container parent, string text, Action onClick)
    {
        var b = new Button { Text = text };
        b.Pressed += onClick;
        parent.AddChild(b);
    }
}
