using Apogee.Game.Autoload;
using Apogee.Game.Bridge;
using Apogee.SimCore.Career;
using Apogee.SimCore.Vessel;
using Godot;

namespace Apogee.Game.Career;

/// <summary>
/// Central Apogee Space Center Hub (KSC-style Career Command Overview):
/// Guides the core gameplay loop cleanly:
///   1. Mission Control (Accept Contracts for Advance &amp; Completion Funds)
///   2. Vehicle Assembly Building / Spaceplane Hangar (Build within Facility Limits &amp; Launch)
///   3. Research &amp; Development (Spend Science to unlock new Tech Tree tiers &amp; inspect Science Archives)
///   4. Upgrade Space Center Facilities (Launch Pad, VAB, Mission Control, R&amp;D, Tracking Station, Astronaut Complex)
/// </summary>
public partial class SpaceCenterController : Control
{
    private Label _currencyLabel = null!;
    private Label _nextStepBanner = null!;
    private VBoxContainer _activeContractsBox = null!;
    private GridContainer _facilitiesGrid = null!;

    public override void _Ready()
    {
        BuildUi();
        RefreshHub();
    }

    private void BuildUi()
    {
        AddChild(new ColorRect { Color = new Color(0.04f, 0.07f, 0.12f), AnchorRight = 1f, AnchorBottom = 1f });

        var root = new VBoxContainer
        {
            AnchorRight = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 24,
            OffsetTop = 18,
            OffsetRight = -24,
            OffsetBottom = -18
        };
        root.AddThemeConstantOverride("separation", 14);
        AddChild(root);

        // Top Bar: Space Center Title + Funds / Science / Reputation Gauges
        var topBar = new HBoxContainer();
        topBar.AddThemeConstantOverride("separation", 14);
        root.AddChild(topBar);

        var title = new Label { Text = "APOGEE SPACE CENTER" };
        title.AddThemeFontSizeOverride("font_size", 26);
        title.AddThemeColorOverride("font_color", new Color(0.92f, 0.96f, 1.0f));
        topBar.AddChild(title);

        topBar.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _currencyLabel = new Label { Text = "Funds: $25,000  |  Science: 0.0  |  Reputation: 0%" };
        _currencyLabel.AddThemeFontSizeOverride("font_size", 18);
        _currencyLabel.AddThemeColorOverride("font_color", new Color(0.55f, 0.96f, 0.65f));
        topBar.AddChild(_currencyLabel);

        AddBtn(topBar, "Main Menu", () => GameSession.Instance.GoToMainMenu());

        // Contextual Career Guide Banner ("What should I do next?")
        var guidePanel = CreateCard(new Color(0.09f, 0.16f, 0.27f, 0.95f), new Color(0.32f, 0.62f, 0.98f, 0.85f));
        root.AddChild(guidePanel);
        _nextStepBanner = new Label
        {
            Text = "",
            AutowrapMode = TextServer.AutowrapMode.Word
        };
        _nextStepBanner.AddThemeFontSizeOverride("font_size", 15);
        _nextStepBanner.AddThemeColorOverride("font_color", new Color(1.0f, 0.90f, 0.52f));
        guidePanel.AddChild(_nextStepBanner);

        // Big Primary Facility Navigation Row
        var navRow = new HBoxContainer();
        navRow.AddThemeConstantOverride("separation", 12);
        root.AddChild(navRow);

        AddHeroBuilding(navRow, "1. MISSION CONTROL", "Accept Contracts • Advance & Completion Funds • World-Firsts",
            new Color(0.16f, 0.34f, 0.58f), () => GameSession.Instance.GoToMissionControl(0));
        AddHeroBuilding(navRow, "2. VAB / LAUNCH PAD", "Assemble Rockets • Check Δv / TWR / Mass Limits • Launch!",
            new Color(0.14f, 0.46f, 0.34f), () => GameSession.Instance.GoToVab(false));
        AddHeroBuilding(navRow, "3. R&D TECH TREE", "Spend Science • Unlock Rocketry, Decouplers, Orbit & Moon Parts",
            new Color(0.38f, 0.26f, 0.58f), () => GameSession.Instance.GoToMissionControl(1));
        AddHeroBuilding(navRow, "4. SPH / RUNWAY", "Build Lifting-Wing Spaceplanes & Jets • Launch Runway",
            new Color(0.52f, 0.32f, 0.14f), () => GameSession.Instance.GoToVab(true));

        // Middle Split: Left = Active Contracts & Quick Launch | Right = Upgradeable Space Center Facilities
        var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        split.AddThemeConstantOverride("separation", 16);
        root.AddChild(split);

        // Left column: Active Contracts & Last Mission Recovery
        var leftCard = CreateCard(new Color(0.06f, 0.09f, 0.14f, 0.92f));
        leftCard.CustomMinimumSize = new Vector2(470, 0);
        leftCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        split.AddChild(leftCard);

        var leftVBox = new VBoxContainer();
        leftVBox.AddThemeConstantOverride("separation", 8);
        leftCard.AddChild(leftVBox);

        var cHdr = new Label { Text = "ACTIVE CONTRACTS & MISSION BRIEFING" };
        cHdr.AddThemeFontSizeOverride("font_size", 16);
        leftVBox.AddChild(cHdr);
        leftVBox.AddChild(new HSeparator());

        var cScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _activeContractsBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _activeContractsBox.AddThemeConstantOverride("separation", 8);
        cScroll.AddChild(_activeContractsBox);
        leftVBox.AddChild(cScroll);

        // Right column: All 6 Upgradeable KSC Facilities (Levels 1 -> 3)
        var rightCard = CreateCard(new Color(0.06f, 0.09f, 0.14f, 0.92f));
        rightCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rightCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        split.AddChild(rightCard);

        var rightVBox = new VBoxContainer();
        rightVBox.AddThemeConstantOverride("separation", 8);
        rightCard.AddChild(rightVBox);

        var fHdr = new Label { Text = "SPACE CENTER FACILITIES (Upgrade with Funds in Career Mode)" };
        fHdr.AddThemeFontSizeOverride("font_size", 16);
        rightVBox.AddChild(fHdr);
        rightVBox.AddChild(new HSeparator());

        _facilitiesGrid = new GridContainer { Columns = 2, SizeFlagsVertical = SizeFlags.ExpandFill };
        _facilitiesGrid.AddThemeConstantOverride("h_separation", 12);
        _facilitiesGrid.AddThemeConstantOverride("v_separation", 12);
        rightVBox.AddChild(_facilitiesGrid);
    }

    private void RefreshHub()
    {
        var session = GameSession.Instance;
        double repPct = CareerSaveData.ReputationPercent(session.Reputation);
        string fundsText = session.Mode == GameMode.Career ? $"${session.Funds:N0}" : "UNLIMITED";
        string sciText = session.Mode == GameMode.Sandbox ? "SANDBOX" : $"{session.SpendableScience:F1} ⚛";

        _currencyLabel.Text = $"[{session.Mode.ToString().ToUpper()}]   Funds: {fundsText}   |   Science: {sciText}   |   Reputation: {repPct:F0}% ★";

        // Contextual progression guidance banner
        int activeCount = session.Contracts.ActiveContracts.Count();
        bool canResearchSomething = session.TechTree.Nodes.Any(n =>
            session.TechTree.CanUnlockNode(n.Id, session.SpendableScience, session.Facilities.GetMaxResearchNodeCost(session.Mode)));

        if (session.Mode == GameMode.Career && activeCount == 0)
            _nextStepBanner.Text = "▶ NEXT STEP: Open MISSION CONTROL to accept your first contract (\"Launch our first vessel! Reach 1,000 m\") and collect Advance Funds!";
        else if (session.Mode != GameMode.Sandbox && canResearchSomething)
            _nextStepBanner.Text = $"▶ RESEARCH READY: You have {session.SpendableScience:F1} Science! Open R&D TECH TREE to unlock new engines, decouplers, and instruments!";
        else if (activeCount > 0)
        {
            var topContract = session.Contracts.ActiveContracts.First();
            _nextStepBanner.Text = $"▶ ACTIVE OBJECTIVE: \"{topContract.Title}\" — Head to the VAB to assemble your rocket and launch to Aurelia Pad!";
        }
        else
            _nextStepBanner.Text = "▶ SANDBOX READY: All 40 parts (incl. Near Future Ion/Nuclear & SCANsat) and Level-3 facilities are unlocked. Open VAB/SPH to build!";

        // Populate active contracts box
        foreach (Node c in _activeContractsBox.GetChildren()) c.QueueFree();

        if (session.LastMissionSummary is { } last)
        {
            var sumCard = CreateCard(new Color(0.10f, 0.22f, 0.16f, 0.90f));
            var lbl = new Label
            {
                Text = $"LAST RECOVERY: {last.VesselName}\n" +
                       $"Max Alt: {SimMathBridge.FormatDistance(last.MaxAltitudeMeters)}  •  +{last.TotalScienceEarned:F1} ⚛ Science  •  +${last.VesselFundsRefunded:N0} Refund ({last.RecoveryRefundFraction * 100:F0}%)",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 12);
            sumCard.AddChild(lbl);
            _activeContractsBox.AddChild(sumCard);
        }

        if (activeCount == 0)
        {
            var empty = new Label
            {
                Text = "No active contracts accepted.\nClick 'MISSION CONTROL' to accept contracts for Advance Funds and mission payouts!",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            empty.AddThemeFontSizeOverride("font_size", 13);
            _activeContractsBox.AddChild(empty);
        }
        else
        {
            foreach (var c in session.Contracts.ActiveContracts)
            {
                var card = CreateCard(new Color(0.10f, 0.15f, 0.24f, 0.92f));
                var lbl = new Label
                {
                    Text = $"★ {c.Title}\n{c.Description}\nCompletion Payout: +${c.RewardFunds:N0}  |  +{c.RewardScience:F0} ⚛  |  +{c.RewardReputation:F0} ★",
                    AutowrapMode = TextServer.AutowrapMode.Word
                };
                lbl.AddThemeFontSizeOverride("font_size", 12);
                card.AddChild(lbl);
                _activeContractsBox.AddChild(card);
            }
        }

        // Quick-launch button for Day-1 Flea-1 starter if valid in Career
        var quickBox = new HBoxContainer();
        quickBox.AddThemeConstantOverride("separation", 8);
        _activeContractsBox.AddChild(quickBox);
        AddBtn(quickBox, "Open Mission Control", () => session.GoToMissionControl(0));
        AddBtn(quickBox, "Quick Launch Flea-1 Starter", () =>
        {
            var flea = StarterCraftFactory.CreateFleaStarter(session.PartRegistry);
            if (session.ValidateCraftForLaunch(flea, out string err))
                session.LaunchCraft(flea, fromRunway: false);
            else
                _nextStepBanner.Text = $"⚠ {err}";
        });

        // Strategia Mod: Space Program Administration Strategies
        _activeContractsBox.AddChild(new HSeparator());
        string activeStratName = session.Strategies.ActiveStrategy?.Title ?? "None Selected";
        var stratHdr = new Label { Text = $"ADMINISTRATION STRATEGY (Active: {activeStratName})" };
        stratHdr.AddThemeFontSizeOverride("font_size", 13);
        stratHdr.AddThemeColorOverride("font_color", new Color(1.0f, 0.85f, 0.45f));
        _activeContractsBox.AddChild(stratHdr);

        foreach (var strat in session.Strategies.AllStrategies)
        {
            bool isActive = string.Equals(session.Strategies.ActiveStrategyId, strat.Id, StringComparison.OrdinalIgnoreCase);
            var sCard = CreateCard(isActive ? new Color(0.14f, 0.26f, 0.18f, 0.94f) : new Color(0.08f, 0.11f, 0.17f, 0.88f));
            var sv = new VBoxContainer();
            sCard.AddChild(sv);

            var sLbl = new Label
            {
                Text = $"{(isActive ? "✓ " : "")}{strat.Title}\n{strat.Description}",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            sLbl.AddThemeFontSizeOverride("font_size", 11);
            sv.AddChild(sLbl);

            if (!isActive)
            {
                string capturedId = strat.Id;
                bool canAfford = session.Mode != GameMode.Career || session.Funds >= strat.ActivationCostFunds;
                var adoptBtn = new Button
                {
                    Text = session.Mode == GameMode.Career ? $"Adopt Strategy (${strat.ActivationCostFunds:N0})" : "Adopt Strategy (Free)",
                    Disabled = !canAfford
                };
                adoptBtn.AddThemeFontSizeOverride("font_size", 11);
                adoptBtn.Pressed += () =>
                {
                    if (session.TryActivateStrategy(capturedId))
                        RefreshHub();
                };
                sv.AddChild(adoptBtn);
            }
            _activeContractsBox.AddChild(sCard);
        }

        // Populate Upgradeable Facilities Grid
        foreach (Node c in _facilitiesGrid.GetChildren()) c.QueueFree();
        foreach (FacilityType fac in Enum.GetValues<FacilityType>())
        {
            var info = session.Facilities.GetInfo(fac);
            var card = CreateCard(new Color(0.08f, 0.12f, 0.20f, 0.92f));
            card.SizeFlagsHorizontal = SizeFlags.ExpandFill;

            var v = new VBoxContainer();
            v.AddThemeConstantOverride("separation", 4);
            card.AddChild(v);

            var nameLbl = new Label { Text = $"{info.Title}   [Level {info.Level} / 3]" };
            nameLbl.AddThemeFontSizeOverride("font_size", 14);
            nameLbl.AddThemeColorOverride("font_color", info.Level == 3 ? new Color(0.45f, 1.0f, 0.58f) : new Color(0.86f, 0.92f, 1.0f));
            v.AddChild(nameLbl);

            var descLbl = new Label { Text = info.BenefitSummary, AutowrapMode = TextServer.AutowrapMode.Word };
            descLbl.AddThemeFontSizeOverride("font_size", 12);
            descLbl.AddThemeColorOverride("font_color", new Color(0.74f, 0.80f, 0.88f));
            v.AddChild(descLbl);

            if (session.Mode == GameMode.Career && info.Level < 3)
            {
                FacilityType captured = fac;
                bool canAfford = session.Funds >= info.UpgradeCostToNext;
                var upBtn = new Button
                {
                    Text = $"Upgrade to Level {info.Level + 1} (${info.UpgradeCostToNext:N0})",
                    Disabled = !canAfford
                };
                upBtn.Pressed += () =>
                {
                    if (session.TryUpgradeFacility(captured))
                        RefreshHub();
                };
                v.AddChild(upBtn);
            }
            else
            {
                var maxLbl = new Label { Text = info.Level >= 3 ? "MAX LEVEL ✓" : "Unrestricted in this mode" };
                maxLbl.AddThemeFontSizeOverride("font_size", 11);
                maxLbl.AddThemeColorOverride("font_color", new Color(0.55f, 0.85f, 0.65f));
                v.AddChild(maxLbl);
            }

            _facilitiesGrid.AddChild(card);
        }
    }

    private static void AddHeroBuilding(HBoxContainer parent, string title, string subtitle, Color bg, Action onClick)
    {
        var btn = new Button
        {
            Text = $"{title}\n{subtitle}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 74)
        };
        var sb = new StyleBoxFlat
        {
            BgColor = bg,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        var hover = (StyleBoxFlat)sb.Duplicate();
        hover.BgColor = bg.Lightened(0.14f);
        btn.AddThemeStyleboxOverride("normal", sb);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeFontSizeOverride("font_size", 13);
        btn.Pressed += onClick;
        parent.AddChild(btn);
    }

    private static PanelContainer CreateCard(Color bg, Color? border = null)
    {
        var p = new PanelContainer();
        var sb = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border ?? new Color(0.24f, 0.42f, 0.70f, 0.48f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 10,
            ContentMarginBottom = 10
        };
        p.AddThemeStyleboxOverride("panel", sb);
        return p;
    }

    private static void AddBtn(Container parent, string text, Action onClick)
    {
        var b = new Button { Text = text };
        b.Pressed += onClick;
        parent.AddChild(b);
    }
}
