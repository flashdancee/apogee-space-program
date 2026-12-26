using Apogee.Game.Autoload;
using Apogee.SimCore.Career;
using Godot;

namespace Apogee.Game.Career;

/// <summary>
/// Full 4-Tab KSP Space Center Administration Suite:
///   Tab 0 — Mission Control: Accept (+Advance Funds) / Decline Available Contracts, Active &amp; Completed, World-Firsts Records
///   Tab 1 — R&amp;D Tech Tree: Branching 11-node horizontal progression enforcing prerequisites &amp; R&amp;D Facility Level caps
///   Tab 2 — Science Archives: Every Body × Biome × Situation × Experiment collected and remaining extraction %
///   Tab 3 — Crew &amp; Flags: Astronaut roster, experience levels, and persistent planted expedition flags
/// </summary>
public partial class MissionControlController : Control
{
    private Label _headerStats = null!;
    private Label _toastLabel = null!;
    private TabContainer _tabs = null!;

    private VBoxContainer _availableContractsBox = null!;
    private VBoxContainer _activeContractsBox = null!;
    private VBoxContainer _worldFirstsBox = null!;
    private HBoxContainer _techTreeTiersBox = null!;
    private VBoxContainer _scienceArchiveBox = null!;
    private VBoxContainer _crewFlagsBox = null!;

    public override void _Ready()
    {
        BuildUi();
        _tabs.CurrentTab = System.Math.Clamp(GameSession.Instance.InitialMissionControlTab, 0, 3);
        RefreshAll();
    }

    private void BuildUi()
    {
        AddChild(new ColorRect { Color = new Color(0.04f, 0.06f, 0.11f), AnchorRight = 1f, AnchorBottom = 1f });

        var rootVBox = new VBoxContainer
        {
            AnchorRight = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 20,
            OffsetTop = 16,
            OffsetRight = -20,
            OffsetBottom = -16
        };
        rootVBox.AddThemeConstantOverride("separation", 10);
        AddChild(rootVBox);

        // Top Navigation Bar
        var topBar = new HBoxContainer();
        topBar.AddThemeConstantOverride("separation", 10);
        rootVBox.AddChild(topBar);

        AddBtn(topBar, "← Space Center", () => GameSession.Instance.GoToSpaceCenter());
        AddBtn(topBar, "VAB (Rockets)", () => GameSession.Instance.GoToVab(false));
        AddBtn(topBar, "SPH (Spaceplanes)", () => GameSession.Instance.GoToVab(true));

        topBar.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _headerStats = new Label { Text = "Funds: $25,000  |  Science: 0.0  |  Reputation: 0%" };
        _headerStats.AddThemeFontSizeOverride("font_size", 17);
        _headerStats.AddThemeColorOverride("font_color", new Color(0.55f, 0.96f, 0.65f));
        topBar.AddChild(_headerStats);

        _toastLabel = new Label { Text = "", Visible = false };
        _toastLabel.AddThemeFontSizeOverride("font_size", 14);
        _toastLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.88f, 0.42f));
        rootVBox.AddChild(_toastLabel);

        // Main 4-Tab Container
        _tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        rootVBox.AddChild(_tabs);

        // TAB 0: Mission Control (Available / Active / World-Firsts)
        var mcSplit = new HBoxContainer { Name = "Mission Control (Contracts)" };
        mcSplit.AddThemeConstantOverride("separation", 12);
        _tabs.AddChild(mcSplit);
        _availableContractsBox = CreateScrollColumn(mcSplit, "AVAILABLE CONTRACTS (Accept for Advance Funds!)");
        _activeContractsBox = CreateScrollColumn(mcSplit, "ACTIVE & COMPLETED CONTRACTS");
        _worldFirstsBox = CreateScrollColumn(mcSplit, "WORLD-FIRSTS RECORDS (Auto-Rewarded)");

        // TAB 1: R&D Horizontal Branching Tech Tree (Tier 0 -> Tier 4 columns)
        var techScroll = new ScrollContainer { Name = "R&D Technology Tree" };
        _techTreeTiersBox = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _techTreeTiersBox.AddThemeConstantOverride("separation", 14);
        techScroll.AddChild(_techTreeTiersBox);
        _tabs.AddChild(techScroll);

        // TAB 2: Science Archives
        var arcScroll = new ScrollContainer { Name = "Science Archives" };
        _scienceArchiveBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _scienceArchiveBox.AddThemeConstantOverride("separation", 8);
        arcScroll.AddChild(_scienceArchiveBox);
        _tabs.AddChild(arcScroll);

        // TAB 3: Crew Complex & Planted Flags
        var crewScroll = new ScrollContainer { Name = "Crew & Planted Flags" };
        _crewFlagsBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _crewFlagsBox.AddThemeConstantOverride("separation", 8);
        crewScroll.AddChild(_crewFlagsBox);
        _tabs.AddChild(crewScroll);
    }

    private void ShowToast(string msg)
    {
        _toastLabel.Text = msg;
        _toastLabel.Visible = true;
    }

    private void RefreshAll()
    {
        var session = GameSession.Instance;
        double repPct = CareerSaveData.ReputationPercent(session.Reputation);
        int activeCount = session.Contracts.ActiveContracts.Count();
        int maxSlots = session.Facilities.GetMaxActiveContracts(session.Mode);
        string slotStr = maxSlots == int.MaxValue ? $"{activeCount}/∞" : $"{activeCount}/{maxSlots}";

        _headerStats.Text = $"[{session.Mode.ToString().ToUpper()}]  Funds: ${session.Funds:N0}  |  Science: {session.SpendableScience:F1} ⚛  |  Rep: {repPct:F0}% ★  |  Contracts: {slotStr}";

        RefreshMissionControlTab(session, activeCount, maxSlots);
        RefreshTechTreeTab(session);
        RefreshScienceArchivesTab(session);
        RefreshCrewTab(session);
    }

    private void RefreshMissionControlTab(GameSession session, int activeCount, int maxSlots)
    {
        Clear(_availableContractsBox);
        foreach (var c in session.Contracts.AvailableContracts)
        {
            string capturedId = c.Id;
            var card = CreateCard(c.IsStoryline ? new Color(0.11f, 0.18f, 0.30f, 0.94f) : new Color(0.09f, 0.13f, 0.21f, 0.92f));
            var v = new VBoxContainer();
            card.AddChild(v);

            string tag = c.IsStoryline ? "[STORYLINE]" : "[AGENCY]";
            string stars = new string('★', System.Math.Clamp(c.PrestigeStars, 1, 3));
            var title = new Label { Text = $"{tag} {stars} {c.Title}", AutowrapMode = TextServer.AutowrapMode.Word };
            title.AddThemeFontSizeOverride("font_size", 14);
            v.AddChild(title);

            var desc = new Label
            {
                Text = $"{c.Agency}\n{c.Description}\nAdvance: +${c.AdvanceFunds:N0}  |  Completion: +${c.RewardFunds:N0}, +{c.RewardScience:F0} ⚛, +{c.RewardReputation:F0} ★",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            desc.AddThemeFontSizeOverride("font_size", 12);
            desc.AddThemeColorOverride("font_color", new Color(0.80f, 0.86f, 0.94f));
            v.AddChild(desc);

            var row = new HBoxContainer();
            bool hasSlot = activeCount < maxSlots;
            var accBtn = new Button
            {
                Text = hasSlot ? $"Accept (+${c.AdvanceFunds:N0} Advance)" : "Mission Control Full (Upgrade L2)",
                Disabled = !hasSlot
            };
            accBtn.Pressed += () =>
            {
                if (session.TryAcceptContract(capturedId, out var accepted) && accepted is not null)
                {
                    ShowToast($"Accepted '{accepted.Title}' — Received +${accepted.AdvanceFunds:N0} Advance Funds!");
                    RefreshAll();
                }
            };
            row.AddChild(accBtn);

            if (!c.IsStoryline)
            {
                var decBtn = new Button { Text = "Decline" };
                decBtn.Pressed += () =>
                {
                    session.TryDeclineContract(capturedId);
                    RefreshAll();
                };
                row.AddChild(decBtn);
            }
            v.AddChild(row);
            _availableContractsBox.AddChild(card);
        }

        // Active & Completed Contracts
        Clear(_activeContractsBox);
        foreach (var c in session.Contracts.ActiveContracts)
        {
            string capturedId = c.Id;
            var card = CreateCard(new Color(0.10f, 0.22f, 0.32f, 0.94f));
            var v = new VBoxContainer();
            card.AddChild(v);
            var lbl = new Label
            {
                Text = $"[ACTIVE] {c.Title}\n{c.Description}\nReward: +${c.RewardFunds:N0}  |  +{c.RewardScience:F0} ⚛  |  +{c.RewardReputation:F0} ★",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 12);
            v.AddChild(lbl);

            var cancelBtn = new Button { Text = $"Cancel (Penalty -${(c.FailurePenaltyFunds > 0 ? c.FailurePenaltyFunds : c.AdvanceFunds):N0})" };
            cancelBtn.Pressed += () =>
            {
                if (session.TryCancelContract(capturedId))
                {
                    ShowToast($"Cancelled contract '{c.Title}'.");
                    RefreshAll();
                }
            };
            v.AddChild(cancelBtn);
            _activeContractsBox.AddChild(card);
        }

        foreach (var c in session.Contracts.CompletedContracts)
        {
            var card = CreateCard(new Color(0.09f, 0.23f, 0.15f, 0.90f));
            var lbl = new Label
            {
                Text = $"[COMPLETED ✓] {c.Title}\nPaid: +${c.RewardFunds:N0}  |  +{c.RewardScience:F0} ⚛",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 12);
            card.AddChild(lbl);
            _activeContractsBox.AddChild(card);
        }

        // World-Firsts Milestones
        Clear(_worldFirstsBox);
        foreach (var wf in session.WorldFirsts.AllMilestones)
        {
            bool done = session.WorldFirsts.AchievedIds.Contains(wf.Id);
            var card = CreateCard(done ? new Color(0.10f, 0.24f, 0.16f, 0.90f) : new Color(0.08f, 0.10f, 0.15f, 0.85f));
            var lbl = new Label
            {
                Text = $"{(done ? "✓" : "○")} {wf.Title}\nAuto-Reward: +${wf.RewardFunds:N0}  |  +{wf.RewardScience:F1} ⚛  |  +{wf.RewardReputation:F0} ★",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 12);
            lbl.AddThemeColorOverride("font_color", done ? new Color(0.65f, 1.0f, 0.72f) : new Color(0.75f, 0.80f, 0.88f));
            card.AddChild(lbl);
            _worldFirstsBox.AddChild(card);
        }
    }

    private void RefreshTechTreeTab(GameSession session)
    {
        Clear(_techTreeTiersBox);
        double rdCap = session.Facilities.GetMaxResearchNodeCost(session.Mode);
        int rdLvl = session.Facilities.GetLevel(FacilityType.ResearchAndDevelopment);

        var grouped = session.TechTree.Nodes.GroupBy(n => n.Tier).OrderBy(g => g.Key);
        foreach (var tierGroup in grouped)
        {
            var colCard = CreateCard(new Color(0.06f, 0.09f, 0.15f, 0.92f));
            colCard.CustomMinimumSize = new Vector2(290, 0);
            _techTreeTiersBox.AddChild(colCard);

            var colV = new VBoxContainer();
            colV.AddThemeConstantOverride("separation", 10);
            colCard.AddChild(colV);

            var tierHdr = new Label { Text = $"TIER {tierGroup.Key}", HorizontalAlignment = HorizontalAlignment.Center };
            tierHdr.AddThemeFontSizeOverride("font_size", 15);
            tierHdr.AddThemeColorOverride("font_color", new Color(0.66f, 0.84f, 1.0f));
            colV.AddChild(tierHdr);
            colV.AddChild(new HSeparator());

            foreach (var node in tierGroup.OrderBy(n => n.ScienceCost))
            {
                bool unlocked = session.TechTree.IsNodeUnlocked(node.Id);
                bool prereqMet = session.TechTree.ArePrerequisitesMet(node);
                bool exceedsRdCap = node.ScienceCost > rdCap + 1e-6;
                bool canUnlock = session.TechTree.CanUnlockNode(node.Id, session.SpendableScience, rdCap);
                string capturedId = node.Id;

                var nCard = CreateCard(unlocked
                    ? new Color(0.10f, 0.26f, 0.16f, 0.94f)
                    : canUnlock
                        ? new Color(0.14f, 0.24f, 0.42f, 0.94f)
                        : new Color(0.08f, 0.10f, 0.15f, 0.88f));
                var nv = new VBoxContainer();
                nCard.AddChild(nv);

                var nTitle = new Label
                {
                    Text = $"{node.Name}\nCost: {(unlocked ? "RESEARCHED ✓" : $"{node.ScienceCost:F0} ⚛ Science")}",
                    AutowrapMode = TextServer.AutowrapMode.Word
                };
                nTitle.AddThemeFontSizeOverride("font_size", 13);
                nv.AddChild(nTitle);

                string prereqText = node.Prerequisites.Count == 0
                    ? "Start Node"
                    : $"Requires: {string.Join(node.RequireAllPrerequisites ? " + " : " / ", node.Prerequisites)}";

                var partNames = node.UnlockedPartIds.Select(pid =>
                    session.PartRegistry.TryGet(pid, out var def) ? def.Name : pid);

                var nDesc = new Label
                {
                    Text = $"{prereqText}\n{node.Description}\nUnlocks: {string.Join(", ", partNames)}",
                    AutowrapMode = TextServer.AutowrapMode.Word
                };
                nDesc.AddThemeFontSizeOverride("font_size", 11);
                nDesc.AddThemeColorOverride("font_color", new Color(0.76f, 0.82f, 0.90f));
                nv.AddChild(nDesc);

                if (!unlocked)
                {
                    string btnLabel = canUnlock
                        ? $"Research ({node.ScienceCost:F0} ⚛)"
                        : exceedsRdCap
                            ? $"Needs R&D Level {rdLvl + 1} (>{rdCap:F0} ⚛)"
                            : !prereqMet
                                ? "Research Prerequisite First"
                                : $"Need {node.ScienceCost - session.SpendableScience:F1} More ⚛";

                    var btn = new Button { Text = btnLabel, Disabled = !canUnlock };
                    btn.Pressed += () =>
                    {
                        if (session.TryUnlockTechNode(capturedId))
                        {
                            ShowToast($"Researched '{node.Name}'! New parts unlocked in the VAB/SPH!");
                            RefreshAll();
                        }
                    };
                    nv.AddChild(btn);
                }

                colV.AddChild(nCard);
            }
        }
    }

    private void RefreshScienceArchivesTab(GameSession session)
    {
        Clear(_scienceArchiveBox);
        var entries = session.CareerScience.ArchiveEntries.OrderBy(e => e.BodyName).ThenBy(e => e.Situation.ToString()).ToList();

        // SCANsat Orbital Cartography Coverage Summary
        var scanHdr = new Label { Text = "SCANSAT ORBITAL CARTOGRAPHY COVERAGE" };
        scanHdr.AddThemeFontSizeOverride("font_size", 14);
        scanHdr.AddThemeColorOverride("font_color", new Color(0.55f, 0.90f, 1.0f));
        _scienceArchiveBox.AddChild(scanHdr);

        var scanRow = new HFlowContainer();
        foreach (var body in session.SolarSystem.Bodies.Where(b => !b.IsStar))
        {
            double altPct = session.ScanSat.GetCoveragePercent(body.Id, SimCore.Science.ScanType.Altimetry);
            double bioPct = session.ScanSat.GetCoveragePercent(body.Id, SimCore.Science.ScanType.Biome);
            var scCard = CreateCard(new Color(0.08f, 0.14f, 0.22f, 0.92f));
            var scLbl = new Label { Text = $"{body.Name}: Radar {altPct:F0}%  |  Biome {bioPct:F0}%" };
            scLbl.AddThemeFontSizeOverride("font_size", 12);
            scCard.AddChild(scLbl);
            scanRow.AddChild(scCard);
        }
        _scienceArchiveBox.AddChild(scanRow);
        _scienceArchiveBox.AddChild(new HSeparator());

        var summary = new Label
        {
            Text = $"ARCHIVED SCIENCE ({session.CareerScience.TotalScience:F1} ⚛ across {entries.Count} completed records)"
        };
        summary.AddThemeFontSizeOverride("font_size", 15);
        _scienceArchiveBox.AddChild(summary);

        if (entries.Count == 0)
        {
            _scienceArchiveBox.AddChild(new Label { Text = "No science archived yet. Run Crew Reports, Mystery Goo, or Thermometers in flight and Transmit or Recover your craft!" });
        }
        else
        {
            foreach (var e in entries)
            {
                double pct = e.MaxPossibleScience > 0.0 ? (e.ScienceEarned / e.MaxPossibleScience) * 100.0 : 100.0;
                var card = CreateCard(new Color(0.08f, 0.13f, 0.21f, 0.92f));
                var lbl = new Label
                {
                    Text = $"{e.BodyName} ({e.Biome} • {e.Situation}) — {e.Title}   |   {e.ScienceEarned:F1} / {e.MaxPossibleScience:F1} ⚛ ({pct:F0}%)",
                    AutowrapMode = TextServer.AutowrapMode.Word
                };
                lbl.AddThemeFontSizeOverride("font_size", 12);
                card.AddChild(lbl);
                _scienceArchiveBox.AddChild(card);
            }
        }

        // [x] Science! Mod: Solar System Remaining Science Opportunities Checklist
        _scienceArchiveBox.AddChild(new HSeparator());
        var todoHdr = new Label { Text = "[x] SCIENCE! — TOP UNCOLLECTED EXPERIMENTS TO TARGET NEXT" };
        todoHdr.AddThemeFontSizeOverride("font_size", 14);
        todoHdr.AddThemeColorOverride("font_color", new Color(0.55f, 1.0f, 0.65f));
        _scienceArchiveBox.AddChild(todoHdr);

        int shown = 0;
        var archivedKeys = new HashSet<string>(entries.Select(e => e.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var body in session.SolarSystem.Bodies.Where(b => !b.IsStar))
        {
            string defaultBiome = body.IsHomeworld ? "LaunchPad" : "Craters";
            foreach (var exp in session.ScienceExperiments)
            {
                foreach (string sitStr in exp.Situations)
                {
                    if (!Enum.TryParse<SimCore.Science.FlightSituation>(sitStr, true, out var sit)) continue;
                    if (!body.Atmosphere.HasAtmosphere && (sit == SimCore.Science.FlightSituation.FlyingLow || sit == SimCore.Science.FlightSituation.FlyingHigh))
                        continue;
                    if (!body.HasOcean && sit == SimCore.Science.FlightSituation.SurfaceSplashed)
                        continue;

                    string effBiome = exp.BiomeDependent ? defaultBiome : "Global";
                    string key = $"{body.Id}:{sit}:{effBiome}:{exp.Id}";
                    if (archivedKeys.Contains(key)) continue;

                    double mult = SimCore.Science.ScienceLedger.GetBodySituationMultiplier(body, sit);
                    double val = System.Math.Round(exp.BaseValue * mult, 1);
                    var todoLbl = new Label { Text = $"  ☐ {body.Name} • {sit} ({effBiome}) — {exp.Title}  (+{val:F1} ⚛)" };
                    todoLbl.AddThemeFontSizeOverride("font_size", 12);
                    todoLbl.AddThemeColorOverride("font_color", new Color(0.78f, 0.86f, 0.94f));
                    _scienceArchiveBox.AddChild(todoLbl);
                    if (++shown >= 14) break;
                }
                if (shown >= 14) break;
            }
            if (shown >= 14) break;
        }
    }

    private void RefreshCrewTab(GameSession session)
    {
        Clear(_crewFlagsBox);

        var hallHdr = new Label { Text = "ASTRONAUT HALL OF FAME — FINAL FRONTIER SERVICE RIBBONS" };
        hallHdr.AddThemeFontSizeOverride("font_size", 15);
        hallHdr.AddThemeColorOverride("font_color", new Color(1.0f, 0.88f, 0.48f));
        _crewFlagsBox.AddChild(hallHdr);

        foreach (var astro in session.CrewRoster.Crew)
        {
            var card = CreateCard(new Color(0.09f, 0.13f, 0.21f, 0.92f));
            var v = new VBoxContainer();
            v.AddThemeConstantOverride("separation", 6);
            card.AddChild(v);

            var lbl = new Label
            {
                Text = $"{astro.Name}  •  {astro.Role}  |  Rank Lv.{astro.ExperienceLevel}  |  Missions: {astro.MissionsFlown}  |  Flight Time: {astro.TotalFlightSeconds / 60.0:F1}m  |  EVAs: {astro.EvaCount}  |  Max G: {astro.MaxGLoadSurvived:F1}G",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 13);
            v.AddChild(lbl);

            var ribbonFlow = new HFlowContainer();
            ribbonFlow.AddThemeConstantOverride("h_separation", 6);
            ribbonFlow.AddThemeConstantOverride("v_separation", 4);
            if (astro.Ribbons.Count == 0)
            {
                var none = new Label { Text = "  No service ribbons yet — Fly missions, reach orbit, dock, or plant flags!" };
                none.AddThemeFontSizeOverride("font_size", 11);
                none.AddThemeColorOverride("font_color", new Color(0.60f, 0.66f, 0.75f));
                ribbonFlow.AddChild(none);
            }
            else
            {
                foreach (var r in astro.Ribbons)
                {
                    var badge = new PanelContainer();
                    var sb = new StyleBoxFlat
                    {
                        BgColor = Color.FromHtml(r.ColorHex) * 0.45f,
                        BorderColor = Color.FromHtml(r.ColorHex),
                        BorderWidthLeft = 2, BorderWidthRight = 2, BorderWidthTop = 2, BorderWidthBottom = 2,
                        CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
                        ContentMarginLeft = 7, ContentMarginRight = 7, ContentMarginTop = 3, ContentMarginBottom = 3
                    };
                    badge.AddThemeStyleboxOverride("panel", sb);
                    var bLbl = new Label { Text = $"[{r.BadgeCode}] {r.Title}" };
                    bLbl.AddThemeFontSizeOverride("font_size", 11);
                    badge.AddChild(bLbl);
                    ribbonFlow.AddChild(badge);
                }
            }
            v.AddChild(ribbonFlow);
            _crewFlagsBox.AddChild(card);
        }

        var flagHdr = new Label { Text = $"\nPLANTED EXPEDITION FLAGS ({session.CrewRoster.PlantedFlags.Count})" };
        flagHdr.AddThemeFontSizeOverride("font_size", 15);
        _crewFlagsBox.AddChild(flagHdr);

        foreach (var f in session.CrewRoster.PlantedFlags)
        {
            var card = CreateCard(new Color(0.18f, 0.16f, 0.10f, 0.90f));
            var lbl = new Label
            {
                Text = $"⚑ {f.PlaqueTitle} ({f.BodyName}) — \"{f.PlaqueText}\" by {f.AstronautName}",
                AutowrapMode = TextServer.AutowrapMode.Word
            };
            lbl.AddThemeFontSizeOverride("font_size", 12);
            card.AddChild(lbl);
            _crewFlagsBox.AddChild(card);
        }
    }

    private static VBoxContainer CreateScrollColumn(HBoxContainer parent, string title)
    {
        var panel = CreateCard(new Color(0.06f, 0.09f, 0.15f, 0.92f));
        panel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        panel.SizeFlagsVertical = SizeFlags.ExpandFill;
        parent.AddChild(panel);

        var outer = new VBoxContainer();
        outer.AddThemeConstantOverride("separation", 8);
        panel.AddChild(outer);

        var hdr = new Label { Text = title };
        hdr.AddThemeFontSizeOverride("font_size", 14);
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
