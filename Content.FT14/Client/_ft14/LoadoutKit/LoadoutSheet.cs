// #Cythisiax Added - Loadout sheet, laid out like a character sheet. The character stands in the middle
// wearing the role's gear with whatever clothing is picked swapped on, and the primary on their back or
// suit storage when it fits. The slots sit around them using the same slot pictures as the real
// inventory, head and face down the left, body down the right, primary and secondary under their feet
// like hands, and the misc pockets under that.
// Every slot can take one thing from either of two places. Faction gear is the role's own gear list
// (NCRA and so on), gear above their rank shows red. When the faction ranks gear by pin, it goes by the
// rank pin the character wears in that role. Loadout gear is the normal
// loadout list, it costs points from the character's budget and checks the same requirements it always
// has. Click a slot to see both lists for it, right click a slot to go back to the default. Picking a loadout item
// shows its name, description and tint options above the list when the item allows them.
// Gear they can't take yet but can earn, more rank or more hours, sits there as a red tile and the
// mouse over says what it needs.
// The sheet only holds the picks, whoever opens it decides how they get saved.

using System.Linq;
using System.Numerics;
using Content.Client._ft14.Loadouts; // #Cythisiax Added - armor and weapon stats
using Content.Client._ft14.Paint; // #Cythisiax Added - tint preview
using Content.Client._ft14.UI;
using Content.Client.Lobby;
using Content.Client.Lobby.UI.ProfileEditorControls; // #Cythisiax Added - Wizden preview view
using Robust.Client.Player; // #Cythisiax Added - local player for playtime
using Content.Client.Players.PlayTimeTracking;
using Content.Client.UserInterface.Controls;
using Content.Shared._ft14.LoadoutKit;
using Content.Shared._ft14.Loadouts; // #Cythisiax Added - the fork gear list per loadout (F14LoadoutGearPrototype)
using Content.Shared.CCVar; // #Cythisiax Added - description length
using Content.Shared.Clothing;  // #Cythisiax Added - Wizden LoadoutSystem.GetJobPrototype
using Content.Shared.Clothing.Components;
using Content.Shared.Preferences.Loadouts; // #Cythisiax Edited - Wizden loadouts, the sheet picks Loadout entries
using Content.Shared.Preferences.Loadouts.Effects; // #Cythisiax Added - points cost and job time requirement effects
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Tooltip = Robust.Client.UserInterface.CustomControls.Tooltip; // #Cythisiax Added
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._ft14.LoadoutKit;

// one filled spot, either a faction gear item or a loadout pick, Entity is what gets drawn
public sealed record SheetPick(string Entity, string? KitItem, Loadout? Loadout); // #Cythisiax Edited - Wizden Loadout

public sealed class LoadoutSheet : BoxContainer
{
    private static readonly ProtoId<ItemSizePrototype> LargeItemSize = "Large"; // #Cythisiax Edited - RA0033: no literal prototype ids

    private static readonly Dictionary<string, SlotFlags> EquipFlags = new()
    {
        ["head"] = SlotFlags.HEAD,
        ["eyes"] = SlotFlags.EYES,
        ["mask"] = SlotFlags.MASK,
        ["neck"] = SlotFlags.NECK,
        ["ears"] = SlotFlags.EARS,
        ["back"] = SlotFlags.BACK,
        ["jumpsuit"] = SlotFlags.INNERCLOTHING,
        ["outerClothing"] = SlotFlags.OUTERCLOTHING,
        ["gloves"] = SlotFlags.GLOVES,
        ["belt"] = SlotFlags.BELT,
        ["shoes"] = SlotFlags.FEET,
    };

    public readonly JobPrototype Job;

    private static Color RankLockColor => UiTheme.Bad; // #Cythisiax Changed - moved to the shared theme colours
    private static Color RankLockTint => UiTheme.Bad.WithAlpha(0.85f); // #Cythisiax Changed - moved to the shared theme colours
    private static Color RankLockFill => UiTheme.BadBg; // #Cythisiax Changed - moved to the shared theme colours
    private static Color PerkSlotTint => UiTheme.Good; // #Cythisiax Added - a perk slot the character has unlocked // #Cythisiax Edited - locked tiles fill red instead of a tint

    public event Action? KitChanged;
    public event Action? LoadoutChanged;
    public event Action? CustomChanged; // #Cythisiax Added - a pick's name, description or tint was edited

    private readonly IEntityManager _entities;
    private readonly IPrototypeManager _prototypes;
    private readonly IComponentFactory _factory;
    private readonly IConfigurationManager _cfg;
    private readonly IPlayerManager _players; // #Cythisiax Added - playtime is per local player
    private readonly JobRequirementsManager _jobRequirements;
    private readonly RoleLoadoutPrototype? _roleProto; // #Cythisiax Added - the Wizden role this job plays with
    private readonly LobbyUIController _lobby;

    private readonly LoadoutKitPrototype _layout;
    private readonly LoadoutKitPrototype? _kit;
    private readonly HumanoidCharacterProfile? _profile;
    private readonly int _budget;
    private readonly bool _includeLoadouts;

    // what's picked, each slot holds as many as its count, null is an empty spot
    private readonly Dictionary<string, SheetPick?[]> _picks = new();
    private readonly List<(string Slot, int Index, SlotButton Button)> _slotButtons = new();
    private readonly Dictionary<SlotButton, EntityUid> _slotIcons = new();

    // every normal loadout that fits on the sheet and the slot it lands in, melee weapons are listed once per weapon slot
    private readonly List<(LoadoutPrototype Proto, string Slot)> _loadouts = new();

    // #Cythisiax Added - the second weapon spot a melee loadout is also listed in
    private readonly HashSet<(string Loadout, string Slot)> _otherHand = new();

    // older loadout picks with no room on the sheet, a full set of pockets and so on, kept so saving
    // doesn't quietly throw them away
    private readonly List<Loadout> _overflow = new();
    private readonly BoxContainer _overflowRow;
    private readonly Label _overflowLabel;

    private readonly ProfilePreviewSpriteView _preview; // #Cythisiax Edited - Wizden preview view (was a plain SpriteView)
    private readonly Label _pickerTitle;
    private readonly Label _points;
    private readonly BoxContainer _extras;
    private readonly LineEdit _search;
    private readonly BoxContainer _lists;

    private EntityUid _dummy;
    private string _selectedSlot = string.Empty;

    // the rank pin the character wears in this role, the faction gear list goes by it when the kit ranks
    // gear by pin, set it before the lists are drawn
    public string? Pin
    {
        get => _pin;
        set
        {
            if (_pin == value)
                return;

            _pin = value;
            if (_selectedSlot.Length > 0)
                RebuildLists();
        }
    }

    private string? _pin;
    private int _selectedIndex;

    // #Cythisiax Added - description and stats per item, so hovering back and forth only spawns each one once
    private readonly Dictionary<EntProtoId, string> _itemInfo = new();

    public LoadoutSheet(
        JobPrototype job,
        HumanoidCharacterProfile? profile,
        LoadoutKitPrototype layout,
        LoadoutKitPrototype? kit,
        bool includeLoadouts,
        int budget)
    {
        _entities = IoCManager.Resolve<IEntityManager>();
        _prototypes = IoCManager.Resolve<IPrototypeManager>();
        _factory = IoCManager.Resolve<IComponentFactory>();
        _cfg = IoCManager.Resolve<IConfigurationManager>();
        _players = IoCManager.Resolve<IPlayerManager>();
        _jobRequirements = IoCManager.Resolve<JobRequirementsManager>();
        _roleProto = _prototypes.TryIndex<RoleLoadoutPrototype>(F14RoleLoadoutExtensions.RoleIdFor(job.ID), out var role) ? role : null; // #Cythisiax Edited
        _lobby = UserInterfaceManager.GetUIController<LobbyUIController>();

        Job = job;
        _profile = profile;
        _layout = layout;
        _kit = kit;
        _includeLoadouts = includeLoadouts;
        _budget = budget;

        Orientation = LayoutOrientation.Horizontal;
        SeparationOverride = 12;
        VerticalExpand = true;
        HorizontalExpand = true;

        foreach (var slot in layout.Slots)
            _picks[slot.Id] = new SheetPick?[Math.Max(1, slot.Count)];

        if (includeLoadouts)
            CollectLoadouts();

        // the character in the middle
        _preview = new ProfilePreviewSpriteView
        {
            Scale = new Vector2(6, 6),
            MinSize = new Vector2(240, 340),
            OverrideDirection = Direction.South,
            HorizontalAlignment = HAlignment.Center,
            VerticalAlignment = VAlignment.Center,
            VerticalExpand = true,
            AutoFrame = false, // #Cythisiax Added - RefreshPreview shows the frame of the picks on the sheet
        };

        var rotateLeft = new Button { Text = "◀", StyleClasses = { "OpenRight" } };
        var rotateRight = new Button { Text = "▶", StyleClasses = { "OpenLeft" } };
        rotateLeft.OnPressed += _ => Rotate(1);
        rotateRight.OnPressed += _ => Rotate(-1);

        var center = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            HorizontalExpand = true,
            SeparationOverride = 4,
            Children =
            {
                new PanelContainer
                {
                    VerticalExpand = true,
                    PanelOverride = UiTheme.Sunken(), // #Cythisiax Changed - moved to the shared theme colours
                    Children = { _preview },
                },
                new BoxContainer
                {
                    Orientation = LayoutOrientation.Horizontal,
                    HorizontalAlignment = HAlignment.Center,
                    Children = { rotateLeft, rotateRight },
                },
                new Label
                {
                    Text = profile?.Name ?? Loc.GetString("loadout-kit-no-character"),
                    HorizontalAlignment = HAlignment.Center,
                },
            },
        };

        _overflowLabel = new Label { HorizontalExpand = true, ClipText = true, StyleClasses = { "LabelSubText" } };
        var overflowClear = new Button { Text = Loc.GetString("loadout-kit-clear") };
        overflowClear.OnPressed += _ =>
        {
            _overflow.Clear();
            RefreshAll();
            LoadoutChanged?.Invoke();
        };
        _overflowRow = new BoxContainer
        {
            Orientation = LayoutOrientation.Horizontal,
            SeparationOverride = 6,
            Visible = false,
            Children = { _overflowLabel, overflowClear },
        };

        var paperdoll = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            MinWidth = 440,
            SeparationOverride = 8,
            Children =
            {
                new BoxContainer
                {
                    Orientation = LayoutOrientation.Horizontal,
                    VerticalExpand = true,
                    SeparationOverride = 8,
                    Children = { SlotColumn(LoadoutKitColumn.Left), center, SlotColumn(LoadoutKitColumn.Right) },
                },
                SlotRow(LoadoutKitColumn.Weapons),
                new Label
                {
                    Text = Loc.GetString("loadout-kit-slot-misc"),
                    HorizontalAlignment = HAlignment.Center,
                    StyleClasses = { "LabelSubText" },
                },
                SlotRow(LoadoutKitColumn.Misc),
                _overflowRow,
            },
        };

        // the lists for the picked slot
        _pickerTitle = new Label { StyleClasses = { "LabelHeading" } };
        _points = new Label { Visible = includeLoadouts, StyleClasses = { "LabelSubText" } };
        _extras = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 4, Visible = false };
        _search = new LineEdit { PlaceHolder = Loc.GetString("loadout-kit-search"), HorizontalExpand = true };
        _search.OnTextChanged += _ => RebuildLists();
        _lists = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 6 };

        var pickerColumn = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            HorizontalExpand = true,
            SeparationOverride = 6,
            Children =
            {
                new BoxContainer
                {
                    Orientation = LayoutOrientation.Horizontal,
                    Children = { _pickerTitle, new Control { HorizontalExpand = true }, _points },
                },
                _extras,
                _search,
                new ScrollContainer
                {
                    VerticalExpand = true,
                    HScrollEnabled = false,
                    Children = { _lists },
                },
            },
        };

        AddChild(paperdoll);
        AddChild(pickerColumn);

        if (profile != null)
        {
            // #Cythisiax Edited - Wizden's preview view makes the dummy, its clothes are put on in RefreshPreview
            _preview.LoadPreview(profile, job, showClothes: false);
            _dummy = _preview.PreviewDummy;
        }

        if (layout.Slots.FirstOrDefault(s => s.Column == LoadoutKitColumn.Weapons) is { } first)
            SelectSlot(first.Id, 0);
        else if (layout.Slots.Count > 0)
            SelectSlot(layout.Slots[0].Id, 0);

        RefreshAll();
    }

    protected override void ExitedTree()
    {
        base.ExitedTree();
        DeleteEntities();
    }

    #region Picks in and out

    public List<LoadoutKitPick> KitPicks()
    {
        var result = new List<LoadoutKitPick>();
        foreach (var (slot, spots) in _picks)
        {
            foreach (var pick in spots)
            {
                if (pick?.KitItem is { } item)
                    result.Add(new LoadoutKitPick(slot, item));
            }
        }

        return result;
    }

    public List<Loadout> LoadoutPicks()
    {
        var result = new List<Loadout>();
        foreach (var spots in _picks.Values)
        {
            foreach (var pick in spots)
            {
                if (pick?.Loadout is { } loadout)
                    result.Add(loadout);
            }
        }

        result.AddRange(_overflow);
        return result;
    }

    // Kit picks from the server, they fill whatever spots the loadout picks left open
    public void SetKitPicks(IReadOnlyList<LoadoutKitPick> picks)
    {
        foreach (var spots in _picks.Values)
        {
            for (var i = 0; i < spots.Length; i++)
            {
                if (spots[i]?.KitItem != null)
                    spots[i] = null;
            }
        }

        foreach (var pick in picks)
        {
            if (!_picks.TryGetValue(pick.Slot, out var spots))
                continue;

            var free = Array.IndexOf(spots, null);
            if (free < 0)
                free = MoveLoadoutAside(pick.Slot); // #Cythisiax Fixed - a melee loadout sat in the faction gun's spot and the gun fell off the sheet
            if (free >= 0)
                spots[free] = new SheetPick(pick.Item, pick.Item, null);
        }

        RefreshAll();
    }

    public void SetLoadoutPicks(IEnumerable<Loadout> picks)
    {
        foreach (var spots in _picks.Values)
        {
            for (var i = 0; i < spots.Length; i++)
            {
                if (spots[i]?.Loadout != null)
                    spots[i] = null;
            }
        }

        _overflow.Clear();
        foreach (var original in picks)
        {
            // own copy so the saved character isn't changed by the sheet
            var pick = original.Clone(); // #Cythisiax Edited - keeps the custom name, description and tint

            // #Cythisiax Edited - a melee weapon fits either weapon slot, so try every slot it is listed for
            // before it counts as having no room. An empty spot first, then one only a kit item is in the way of
            // (the kit item gives up its spot, the loadout pick was there first).
            var fits = FitsFor(pick);
            if (!TryPlace(fits, pick, false) && !TryPlace(fits, pick, true))
                _overflow.Add(pick);
        }

        RefreshAll();
    }

    // #Cythisiax Added - the spots a loadout pick can go in, its own weapon spot before the other one
    private List<(LoadoutPrototype Proto, string Slot)> FitsFor(Loadout pick)
    {
        return _loadouts.Where(l => l.Proto.ID == pick.Prototype.Id && _picks.ContainsKey(l.Slot))
            .OrderBy(l => _otherHand.Contains((l.Proto.ID, l.Slot)))
            .ToList();
    }

    // #Cythisiax Added - moves a loadout pick out of this slot into another it fits, returns the freed spot or -1
    private int MoveLoadoutAside(string slot)
    {
        var spots = _picks[slot];
        for (var i = 0; i < spots.Length; i++)
        {
            if (spots[i] is not { Loadout: { } loadout })
                continue;

            var elsewhere = FitsFor(loadout).Where(l => l.Slot != slot).ToList();
            if (!TryPlace(elsewhere, loadout, false))
                continue;

            spots[i] = null;
            return i;
        }

        return -1;
    }

    // #Cythisiax Added
    private bool TryPlace(List<(LoadoutPrototype Proto, string Slot)> fits, Loadout pick, bool overKit)
    {
        foreach (var (proto, slot) in fits)
        {
            var spots = _picks[slot];
            var free = Array.FindIndex(spots, p => p == null || overKit && p.Loadout == null);
            if (free < 0)
                continue;

            spots[free] = new SheetPick(ItemOf(proto), null, pick);
            return true;
        }

        return false;
    }

    public void ClearAll()
    {
        var hadKit = KitPicks().Count > 0;
        var hadLoadout = LoadoutPicks().Count > 0;
        foreach (var spots in _picks.Values)
            Array.Fill(spots, null);
        _overflow.Clear();

        RefreshAll();
        if (hadKit)
            KitChanged?.Invoke();
        if (hadLoadout)
            LoadoutChanged?.Invoke();
    }

    #endregion

    #region Slots

    private BoxContainer SlotColumn(LoadoutKitColumn column)
    {
        var box = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            SeparationOverride = 4,
            VerticalAlignment = VAlignment.Top,
        };

        foreach (var slot in _layout.Slots.Where(s => s.Column == column))
        {
            for (var i = 0; i < Math.Max(1, slot.Count); i++)
                box.AddChild(BuildSlot(slot, i));
        }

        return box;
    }

    private BoxContainer SlotRow(LoadoutKitColumn column)
    {
        var box = new BoxContainer
        {
            Orientation = LayoutOrientation.Horizontal,
            SeparationOverride = 4,
            HorizontalAlignment = HAlignment.Center,
        };

        foreach (var slot in _layout.Slots.Where(s => s.Column == column))
        {
            for (var i = 0; i < Math.Max(1, slot.Count); i++)
                box.AddChild(BuildSlot(slot, i));
        }

        return box;
    }

    private SlotButton BuildSlot(LoadoutKitSlot slot, int index)
    {
        var button = new SlotButton
        {
            ButtonTexturePath = "Slots/" + slot.Icon,
            FullButtonTexturePath = "SlotBackground",
            SlotName = slot.Id + index,
        };

        button.Pressed += (args, _) =>
        {
            // #Cythisiax Added - a perk slot without the perk can't be picked, the red and the mouse over say why
            if (SlotPerkMissing(slot))
            {
                args.Handle();
                return;
            }

            if (args.Function == EngineKeyFunctions.UIClick)
            {
                SelectSlot(slot.Id, index);
                args.Handle();
            }
            else if (args.Function == EngineKeyFunctions.UIRightClick)
            {
                SelectSlot(slot.Id, index);
                SetSpot(null);
                args.Handle();
            }
        };

        _slotButtons.Add((slot.Id, index, button));
        return button;
    }

    // #Cythisiax Added - whether the character is missing the perk this slot needs
    private bool SlotPerkMissing(LoadoutKitSlot slot)
    {
        return slot.Trait is { } trait && (_profile == null || !_profile.TraitPreferences.Contains(trait));
    }

    private void SelectSlot(string slot, int index)
    {
        _selectedSlot = slot;
        _selectedIndex = index;

        foreach (var (slotId, i, button) in _slotButtons)
            button.Highlight = slotId == slot && i == index;

        var slotName = _layout.TryGetSlot(slot, out var proto) ? Loc.GetString(proto.Name) : slot;
        _pickerTitle.Text = Loc.GetString("loadout-kit-pick-for", ("slot", slotName));
        RebuildExtras();
        RebuildLists();
    }

    #endregion

    #region Lists

    private void RebuildLists()
    {
        _lists.RemoveAllChildren();
        if (string.IsNullOrEmpty(_selectedSlot))
            return;

        var current = _picks[_selectedSlot][_selectedIndex];
        var filter = _search.Text.Trim();

        var top = new GridContainer { Columns = 4, HSeparationOverride = 4, VSeparationOverride = 4 };
        // faction roles get two choices on worn spots, keep what the role normally wears or wear nothing there
        if (_kit != null && _layout.TryGetSlot(_selectedSlot, out var worn) && worn.EquipSlot != null)
        {
            // #Cythisiax Edited - Default shows the power armour frame for jobs that spawn in one
            var defaultFrame = DefaultFrame(_selectedSlot);
            top.AddChild(BuildTile(defaultFrame, Loc.GetString("loadout-kit-default"), null, true, current == null,
                DefaultTooltip(defaultFrame), () => SetSpot(null)));
            var nothingPicked = current?.KitItem == LoadoutKitPick.Empty;
            var nothing = BuildTile(null, Loc.GetString("loadout-kit-none"), null, true, nothingPicked,
                Loc.GetString("loadout-sheet-nothing-tooltip"),
                () => SetSpot(new SheetPick(LoadoutKitPick.Empty, LoadoutKitPick.Empty, null)));

            // picked Nothing shows red like the empty slot, not the usual green
            if (nothingPicked && nothing is ContainerButton nothingButton)
                nothingButton.StyleBoxOverride = new StyleBoxFlat { BackgroundColor = UiTheme.BadBg }; // #Cythisiax Changed - moved to the shared theme colours

            top.AddChild(nothing);
        }
        else
        {
            top.AddChild(BuildTile(null, Loc.GetString("loadout-kit-none"), null, true, current == null, null, () => SetSpot(null)));
        }
        _lists.AddChild(top);

        // faction gear, what the role spawns with
        if (_kit != null)
        {
            var grid = NewGrid();
            // #Cythisiax Edited - hand in role hours for gear that needs them
            foreach (var (id, tier, allowed, hours, tracker) in _kit.EntriesFor(Job.ID, _selectedSlot, Pin, Playtime()))
            {
                var name = ItemName(id);
                if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;

                // #Cythisiax Edited - gear they can't take yet goes red, the mouse over says what it needs
                var level = _kit.LevelFor(Job.ID, Pin);
                string? rankLock = null;
                if (!allowed)
                {
                    var needs = new List<string>();
                    if (tier > level)
                        needs.Add(Loc.GetString("loadout-kit-tier-locked"));
                    if (hours > 0)
                        needs.Add(Loc.GetString("loadout-kit-hours-locked", ("hours", hours), ("role", TrackerName(tracker))));
                    rankLock = string.Join("\n", needs);
                }
                var item = id.Id;
                grid.AddChild(BuildTile(id, name, null, allowed, current?.KitItem == item,
                    rankLock == null ? name : $"{name}\n{rankLock}",
                    () => SetSpot(new SheetPick(item, item, null)), rankLock));
            }

            AddSection(Loc.GetString("loadout-sheet-faction-gear"), grid);
        }

        // normal loadouts, cost points and check requirements
        if (_includeLoadouts && _profile != null)
        {
            var grid = NewGrid();
            var others = LoadoutPicks().Where(p => !ReferenceEquals(p, current?.Loadout)).ToList();
            // #Cythisiax Edited - the role as it stands without this spot, Wizden's effects work out the points left
            var role = RoleFor(others);
            var view = _profile.WithLoadout(role);
            var remaining = role.Points ?? 0;
            var points = role.Points;

            // #Cythisiax Added - gear the faction list already has isn't shown again down here
            var factionItems = new HashSet<string>();
            if (_kit != null)
            {
                foreach (var entry in _kit.EntriesFor(Job.ID, _selectedSlot, Pin, Playtime()))
                    factionItems.Add(entry.Item1.Id);
            }

            foreach (var (proto, slot) in _loadouts)
            {
                if (slot != _selectedSlot)
                    continue;

                // #Cythisiax Added - unless it's the one already picked from here
                // #Cythisiax Fixed - or it's clothing that can be renamed or tinted, the free faction copy can't be
                if (factionItems.Contains(ItemOf(proto)) && current?.Loadout?.Prototype.Id != proto.ID
                    && !CustomisableClothing(proto))
                    continue;

                var name = LoadoutName(proto);
                if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;

                // #Cythisiax Fixed - gear that only costs too much shows greyed out instead of vanishing, so the check pretends there are enough points
                var cost = LoadoutCost(proto.ID);
                if (points != null)
                    role.Points = Math.Max(remaining, cost);

                var usable = role.IsValid(view, _players.LocalSession, proto.ID, IoCManager.Instance!, out _); // #Cythisiax Fixed - without the session hour requirements always passed, then the server dropped the pick on save

                // same as the old tab, gear this role and character can't take isn't shown, other factions' stuff and so on
                // #Cythisiax Edited - except gear that only needs more hours, that shows red with what it needs
                var picked = current?.Loadout?.Prototype.Id == proto.ID;
                var timeLock = usable ? null : TimeLock(proto, role, view);
                role.Points = points;
                if (!usable && !picked && timeLock == null)
                    continue;

                var affordable = cost <= remaining;
                var tooltip = timeLock != null ? $"{name}\n{timeLock}"
                    : affordable ? name : Loc.GetString("loadout-sheet-no-points");
                var loadoutProto = proto;
                // #Cythisiax Edited - clicking the one already picked keeps its custom name, description and tint
                var kept = picked ? current?.Loadout : null;
                grid.AddChild(BuildTile(ItemOf(proto), name, cost, usable && affordable, picked, tooltip,
                    () => SetSpot(new SheetPick(ItemOf(loadoutProto), null,
                        kept ?? new Loadout { Prototype = loadoutProto.ID })), timeLock));
            }

            AddSection(Loc.GetString("loadout-sheet-loadout-gear"), grid);
        }
    }

    // #Cythisiax Added - a loadout for a worn spot with a name, description or tint the player can set
    private bool CustomisableClothing(LoadoutPrototype proto)
    {
        return _layout.TryGetSlot(_selectedSlot, out var slotDef) && slotDef.EquipSlot != null
            && _prototypes.TryIndex<F14LoadoutGearPrototype>(proto.ID, out var gear)
            && (gear.CustomName || gear.CustomDescription || gear.CustomColorTint);
    }

    // #Cythisiax Added - When a loadout fails only on hours played it can still be earned, so it's shown
    // locked with the reasons. Null when anything else blocks it, like the wrong faction or species.
    // #Cythisiax Edited - reads Wizden's job time requirement effect (JobRequirementLoadoutEffect) for the hours
    private string? TimeLock(LoadoutPrototype proto, RoleLoadout role, HumanoidCharacterProfile view)
    {
        var reasons = new List<string>();
        foreach (var effect in proto.Effects)
        {
            if (effect.Validate(view, role, _players.LocalSession, IoCManager.Instance!, out var why)) // #Cythisiax Fixed - check this player's hours
                continue;

            if (effect is not JobRequirementLoadoutEffect || why == null)
                return null;

            reasons.Add(why.ToString());
        }

        return reasons.Count == 0 ? null : string.Join("\n", reasons);
    }

    // the role a playtime tracker counts, for the mouse over
    private string TrackerName(string? tracker)
    {
        if (tracker == null)
            return string.Empty;

        foreach (var job in _prototypes.EnumeratePrototypes<JobPrototype>())
        {
            if (job.PlayTimeTracker == tracker)
                return job.LocalizedName;
        }

        return tracker;
    }

    private static GridContainer NewGrid()
    {
        return new GridContainer { Columns = 4, HSeparationOverride = 4, VSeparationOverride = 4 };
    }

    private void AddSection(string title, GridContainer grid)
    {
        _lists.AddChild(new Label { Text = title, StyleClasses = { "LabelSubText" }, Margin = new Thickness(0f, 6f, 0f, 0f) });
        if (grid.ChildCount == 0)
        {
            _lists.AddChild(new Label
            {
                Text = Loc.GetString("loadout-kit-empty-slot"),
                StyleClasses = { "LabelSubText" },
            });
            return;
        }

        _lists.AddChild(grid);
    }

    private Control BuildTile(EntProtoId? id, string name, int? cost, bool allowed, bool picked, string? tooltip, Action onPick, string? rankLock = null)
    {
        var icon = new EntityPrototypeView
        {
            Scale = new Vector2(2, 2),
            MinSize = new Vector2(64, 64),
            HorizontalAlignment = HAlignment.Center,
        };
        if (id != null)
            icon.SetPrototype(id);

        var box = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            Margin = new Thickness(4f),
            Children =
            {
                icon,
                new Label
                {
                    Text = ShortName(name),
                    HorizontalExpand = true,
                    Align = Label.AlignMode.Center,
                    StyleClasses = { "LabelSubText" },
                },
            },
        };

        if (cost != null)
        {
            box.AddChild(new Label
            {
                Text = Loc.GetString("loadout-sheet-cost", ("cost", cost.Value)),
                HorizontalAlignment = HAlignment.Center,
                StyleClasses = { "LabelSubText" },
            });
        }

        // #Cythisiax Edited - locked tiles don't print the reason any more, the whole tile goes red and
        // the mouse over says what it needs, so nothing gets cut off
        var tile = new ContainerButton
        {
            ToggleMode = true,
            Pressed = picked,
            Disabled = !allowed,
            MinSize = new Vector2(132, 104),
            MaxWidth = 132,
            ToolTip = tooltip,
            StyleClasses = { ContainerButton.StyleClassButton },
            Modulate = rankLock != null ? Color.White : allowed ? Color.White : new Color(1f, 1f, 1f, 0.4f),
            Children = { box },
        };

        if (rankLock != null)
        {
            tile.StyleBoxOverride = new StyleBoxFlat
            {
                BackgroundColor = RankLockFill,
                BorderColor = RankLockColor,
                BorderThickness = new Thickness(1),
            };
        }

        // #Cythisiax Added - the mouse over also gives the description, protection and weapon stats, suggestion 186
        if (id is { } item && !string.IsNullOrEmpty(item.Id) && _prototypes.HasIndex<EntityPrototype>(item.Id))
            tile.TooltipSupplier = _ => InfoTooltip(item, tooltip);

        tile.OnPressed += _ => onPick();
        return tile;
    }

    // #Cythisiax Added - the tile's own text, then what the item is and does. Read off a spare copy of the item
    // that's deleted right after
    private Control InfoTooltip(EntProtoId id, string? text)
    {
        if (!_itemInfo.TryGetValue(id, out var info))
        {
            var item = _entities.SpawnEntity(id, MapCoordinates.Nullspace);
            var description = _entities.GetComponent<MetaDataComponent>(item).EntityDescription;
            info = (description.Length > 0 ? "\n" + FormattedMessage.EscapeText(description) : string.Empty)
                   + LoadoutStatText.Build(item, _entities, _prototypes);
            _entities.DeleteEntity(item);
            _itemInfo[id] = info;
        }

        var tooltip = new Tooltip { MaxWidth = 400 };
        tooltip.SetMessage(FormattedMessage.FromMarkupPermissive((FormattedMessage.EscapeText(text ?? string.Empty) + info).TrimStart('\n')));
        return tooltip;
    }

    #endregion

    #region Extras

    // name, description and tint for the loadout item in the selected spot, only what the item allows
    private void RebuildExtras()
    {
        _extras.RemoveAllChildren();
        _extras.Visible = false;

        if (_selectedSlot.Length == 0
            || _picks[_selectedSlot][_selectedIndex] is not { Loadout: { } loadout } pick
            || !_prototypes.TryIndex<F14LoadoutGearPrototype>(loadout.Prototype.Id, out var gear))
            return;

        if (gear.CustomName)
        {
            var edit = new LineEdit
            {
                HorizontalExpand = true,
                PlaceHolder = ItemName(pick.Entity),
                IsValid = text => text.Length <= F14LoadoutCustomization.MaxNameLength,
                Text = loadout.CustomName ?? string.Empty,
            };
            edit.OnTextChanged += args =>
            {
                loadout.CustomName = string.IsNullOrWhiteSpace(args.Text) ? null : args.Text;
                CustomChanged?.Invoke();
            };
            _extras.AddChild(Row(Loc.GetString("loadout-sheet-custom-name"), edit));
        }

        if (gear.CustomDescription)
        {
            var max = _cfg.GetCVar(CCVars.MaxFlavorTextLength);
            var edit = new LineEdit
            {
                HorizontalExpand = true,
                PlaceHolder = Loc.GetString("loadout-sheet-custom-description-placeholder"),
                IsValid = text => text.Length <= max,
                Text = loadout.CustomDescription ?? string.Empty,
            };
            edit.OnTextChanged += args =>
            {
                loadout.CustomDescription = string.IsNullOrWhiteSpace(args.Text) ? null : args.Text;
                CustomChanged?.Invoke();
            };
            _extras.AddChild(Row(Loc.GetString("loadout-sheet-custom-description"), edit));
        }

        if (gear.CustomColorTint)
        {
            var tinted = F14LoadoutCustomization.TryGetTint(gear, loadout, out var color);
            var toggle = new Button
            {
                Text = Loc.GetString("loadout-sheet-tint"),
                ToggleMode = true,
                Pressed = tinted,
                HorizontalAlignment = HAlignment.Left,
            };
            var sliders = new ColorSelectorSliders
            {
                HorizontalExpand = true,
                Color = tinted ? color : Color.White,
                Visible = tinted,
            };

            toggle.OnToggled += args =>
            {
                sliders.Visible = args.Pressed;
                loadout.CustomColorTint = args.Pressed ? sliders.Color.ToHex() : null;
                // the icons and the character are drawn fresh, so a tint taken off really goes away
                RefreshSlots();
                RefreshPreview();
                CustomChanged?.Invoke();
            };
            sliders.OnColorChanged += picked =>
            {
                loadout.CustomColorTint = picked.ToHex();
                // only repaint, this fires all the way along a slider drag
                RefreshSlots();
                TintPreview();
                CustomChanged?.Invoke();
            };

            _extras.AddChild(toggle);
            _extras.AddChild(sliders);
        }

        _extras.Visible = _extras.ChildCount > 0;
    }

    // #Cythisiax Added - shows a pick's tint on the things drawn for it
    private void Tint(EntityUid uid, Loadout? loadout)
    {
        if (loadout != null
            && _prototypes.TryIndex<F14LoadoutGearPrototype>(loadout.Prototype.Id, out var gear)
            && F14LoadoutCustomization.TryGetTint(gear, loadout, out var color))
            _entities.System<PaintedObjectVisualsSystem>().Tint(uid, color);
    }

    // #Cythisiax Added - the tinted picks on the preview character, found by what they are
    private void TintPreview()
    {
        var inventory = _entities.System<InventorySystem>();
        if (!inventory.TryGetSlots(_dummy, out var slots))
            return;

        foreach (var spots in _picks.Values)
        {
            foreach (var pick in spots)
            {
                if (pick?.Loadout is not { CustomColorTint: not null } loadout)
                    continue;

                foreach (var def in slots)
                {
                    if (inventory.TryGetSlotEntity(_dummy, def.Name, out var worn)
                        && _entities.GetComponent<MetaDataComponent>(worn.Value).EntityPrototype?.ID == pick.Entity)
                        Tint(worn.Value, loadout);
                }
            }
        }
    }

    private static BoxContainer Row(string label, Control control)
    {
        return new BoxContainer
        {
            Orientation = LayoutOrientation.Horizontal,
            SeparationOverride = 6,
            Children = { new Label { Text = label, MinWidth = 90 }, control },
        };
    }

    #endregion

    #region Changes

    private void SetSpot(SheetPick? pick)
    {
        if (string.IsNullOrEmpty(_selectedSlot))
            return;

        var spots = _picks[_selectedSlot];
        var old = spots[_selectedIndex];
        spots[_selectedIndex] = pick;
        if (pick?.Loadout is { } added)
            DropOverLimit(added); // #Cythisiax Added

        var kitChanged = old?.KitItem != null || pick?.KitItem != null;
        var loadoutChanged = old?.Loadout != null || pick?.Loadout != null;

        // filling a misc pocket moves on to the next empty one, so stacking up stimpaks is quick
        if (pick != null && spots.Length > 1)
        {
            var next = Array.IndexOf(spots, null);
            if (next >= 0)
                _selectedIndex = next;
        }

        RefreshAll();
        SelectSlot(_selectedSlot, _selectedIndex);

        if (kitChanged)
            KitChanged?.Invoke();
        if (loadoutChanged)
            LoadoutChanged?.Invoke();
    }

    // #Cythisiax Added - Saving keeps only as many picks per loadout group as the group allows (one lighter, one
    // magazine, one melee weapon...) and never the same pick twice. Take the older ones off the sheet right away,
    // so what the player sees is what gets saved instead of an item quietly going missing after Save.
    private void DropOverLimit(Loadout added)
    {
        if (GroupOf(added.Prototype) is not { } group)
            return;

        var over = group.MaxLimit > 0 ? LoadoutPicks().Count(p => group.Loadouts.Contains(p.Prototype)) - group.MaxLimit : 0;
        foreach (var spots in _picks.Values)
        {
            for (var i = 0; i < spots.Length; i++)
            {
                if (spots[i]?.Loadout is not { } other || ReferenceEquals(other, added))
                    continue;

                if (other.Prototype != added.Prototype && (over <= 0 || !group.Loadouts.Contains(other.Prototype)))
                    continue;

                spots[i] = null;
                over--;
            }
        }

        _overflow.RemoveAll(p => p.Prototype == added.Prototype
            || over > 0 && group.Loadouts.Contains(p.Prototype) && over-- > 0);
    }

    // #Cythisiax Added - the first of this role's groups that lists the loadout, null when the role can't save it
    private LoadoutGroupPrototype? GroupOf(ProtoId<LoadoutPrototype> loadout)
    {
        foreach (var candidate in _roleProto?.Groups ?? new List<ProtoId<LoadoutGroupPrototype>>())
        {
            if (_prototypes.TryIndex(candidate, out var group) && group.Loadouts.Contains(loadout))
                return group;
        }

        return null;
    }

    private void RefreshAll()
    {
        RefreshSlots();
        RefreshOverflow();
        RefreshPoints();
        RefreshPreview();
        RebuildExtras();
        RebuildLists();
    }

    private void RefreshOverflow()
    {
        _overflowRow.Visible = _overflow.Count > 0;
        if (_overflow.Count == 0)
            return;

        var names = _overflow.Select(p => _prototypes.TryIndex<LoadoutPrototype>(p.Prototype.Id, out var proto)
            ? LoadoutName(proto)
            : p.Prototype.Id);
        _overflowLabel.Text = Loc.GetString("loadout-sheet-overflow", ("items", string.Join(", ", names)));
        _overflowLabel.ToolTip = _overflowLabel.Text;
    }

    private void RefreshPoints()
    {
        if (!_includeLoadouts)
            return;

        var used = LoadoutPicks().Sum(p => LoadoutCost(p.Prototype.Id));
        _points.Text = Loc.GetString("loadout-sheet-points", ("points", _budget - used), ("max", _budget));
    }

    private void RefreshSlots()
    {
        foreach (var (slot, index, button) in _slotButtons)
        {
            if (_slotIcons.Remove(button, out var old))
                _entities.DeleteEntity(old);

            if (_picks[slot][index] is { } pick && _prototypes.HasIndex<EntityPrototype>(pick.Entity))
            {
                var icon = _entities.SpawnEntity(pick.Entity, MapCoordinates.Nullspace);
                Tint(icon, pick.Loadout); // #Cythisiax Added
                _slotIcons[button] = icon;
                button.SetEntity(icon);
            }
            // #Cythisiax Added - nothing picked, show the frame the job spawns in
            else if (_picks[slot][index] == null && DefaultFrame(slot) is { } frame && _prototypes.HasIndex(frame))
            {
                var icon = _entities.SpawnEntity(frame, MapCoordinates.Nullspace);
                _slotIcons[button] = icon;
                button.SetEntity(icon);
            }
            else
            {
                button.SetEntity(null);
            }

            // a spot picked to be left empty goes red so it doesn't look like the role's normal gear
            var empty = _picks[slot][index]?.KitItem == LoadoutKitPick.Empty;
            button.Modulate = empty ? RankLockTint : Color.White;
            button.ToolTip = empty ? Loc.GetString("loadout-sheet-nothing-tooltip") : null;

            // #Cythisiax Added - say which frame an empty armour spot spawns with
            if (_picks[slot][index] == null && DefaultFrame(slot) is { } spawnFrame)
                button.ToolTip = DefaultTooltip(spawnFrame);

            // #Cythisiax Added - a perk slot goes red without the perk and green with it
            if (_layout.TryGetSlot(slot, out var slotDef) && slotDef.Trait is { } trait)
            {
                var perk = Loc.GetString($"trait-name-{trait}");
                var missing = SlotPerkMissing(slotDef);
                button.Modulate = missing || empty ? RankLockTint : PerkSlotTint;
                button.ToolTip = missing
                    ? Loc.GetString("loadout-sheet-perk-needed", ("perk", perk))
                    : empty ? button.ToolTip : Loc.GetString("loadout-sheet-perk-owned", ("perk", perk));
            }
        }
    }

    // #Cythisiax Added - the frame this role spawns in when this armour spot is left on Default
    private EntProtoId? DefaultFrame(string slot)
    {
        if (_kit == null || !_layout.TryGetSlot(slot, out var def) || def.EquipSlot != LoadoutKitFrames.ArmorEquipSlot
            || !_kit.DefaultFrames.TryGetValue(Job.ID, out var frame))
            return null;

        return frame;
    }

    private string DefaultTooltip(EntProtoId? frame)
    {
        return frame is { } id
            ? Loc.GetString("loadout-sheet-default-frame-tooltip", ("frame", ItemName(id)))
            : Loc.GetString("loadout-sheet-default-tooltip");
    }

    // Role gear first, then every picked piece of clothing swapped into its spot, then the primary on
    // the suit storage or back when it fits there
    private void RefreshPreview()
    {
        if (_profile == null || !_entities.EntityExists(_dummy))
            return;

        // #Cythisiax Edited - Wizden redraws the dummy with its job clothes and role loadout, then the picks go on
        _preview.LoadPreview(_profile, Job, showClothes: true);
        _dummy = _preview.PreviewDummy;

        // #Cythisiax Added - a power armour frame can't be worn, it takes the character's place
        _preview.ShowFrame(_kit == null ? null
            : LoadoutKitFrames.FrameFor(_prototypes, _factory, _kit, Job.ID, KitPicks(), _profile.WithLoadout(RoleFor(LoadoutPicks()))));

        // #Cythisiax Edited - the swap loop moved to LoadoutKitPreviewDresser, the other previews use it too (issue 192)
        var shown = new List<LoadoutKitPick>();
        foreach (var (slot, spots) in _picks)
        {
            if (spots[0] is { } pick)
                shown.Add(new LoadoutKitPick(slot, pick.KitItem == LoadoutKitPick.Empty ? LoadoutKitPick.Empty : pick.Entity));
        }

        LoadoutKitPreviewDresser.Dress(_entities, _prototypes, _dummy, _layout, shown);
        TintPreview(); // #Cythisiax Added
    }

    private void Rotate(int step)
    {
        var dir = (int) (_preview.OverrideDirection ?? Direction.South) / 2;
        _preview.OverrideDirection = (Direction) (((dir + step) % 4 + 4) % 4 * 2);
    }

    private void DeleteEntities()
    {
        foreach (var icon in _slotIcons.Values)
            _entities.DeleteEntity(icon);
        _slotIcons.Clear();

        if (_entities.EntityExists(_dummy))
            _entities.DeleteEntity(_dummy);
        _dummy = EntityUid.Invalid;
    }

    #endregion

    #region Loadout list

    // Works out which slot each normal loadout goes in. Guns and melee from the Weapons category go in the hands,
    // big ones as the primary and small ones as the secondary. Clothing goes where it's worn, everything else in misc.
    // #Cythisiax Edited - weapon slots go by the loadout's category now, see below
    private void CollectLoadouts()
    {
        var miscSlot = _layout.Slots.FirstOrDefault(s => s.Column == LoadoutKitColumn.Misc)?.Id;
        var large = _prototypes.TryIndex(LargeItemSize, out var largeSize) ? largeSize.Weight : int.MaxValue;

        foreach (var proto in _prototypes.EnumeratePrototypes<LoadoutPrototype>())
        {
            // #Cythisiax Edited - the gear list is the F14 loadout gear with the same id, Wizden loadouts have no items
            if (!_prototypes.TryIndex<F14LoadoutGearPrototype>(proto.ID, out var gear) || gear.Items.Count == 0
                || !_prototypes.TryIndex<EntityPrototype>(gear.Items[0], out var item))
                continue;

            // #Cythisiax Fixed - only loadouts one of the role's groups lists can be saved. The sheet also offered the
            // ones no group has (vanilla leftovers like the breath mask), and those vanished on Save.
            if (GroupOf(proto.ID) == null)
                continue;

            string? slot = null;
            // #Cythisiax Fixed - the loadout's own category decides first. Only Weapons loadouts go in the weapon
            // slots, so a lighter or a guitar (anything that can hit) labelled Items never takes a weapon's spot.
            // Loadouts with a vague category (Roles, Uncategorized) still go by what the item is, lighters excluded,
            // they count as melee weapons (1 heat when lit).
            var isWeapon = item.TryComp<GunComponent>(out _, _factory) || item.TryComp<MeleeWeaponComponent>(out _, _factory);
            // #Cythisiax Edited - Wizden loadouts have no category, anything that can hit and isn't a lighter takes a weapon spot
            // #Cythisiax Fixed - a canteen, a guitar or olive oil can hit too and took the weapon's spot. Plain items never
            // do now, and fist weapons go on the hands like the gloves they are
            var gloves = item.TryComp<ClothingComponent>(out var worn, _factory) && (worn.Slots & SlotFlags.GLOVES) != 0;
            var weaponSlot = isWeapon && !IsLighter(item) && !gloves && GroupOf(proto.ID)?.ID != "F14LoadoutItems";
            if (weaponSlot)
            {
                var big = item.TryComp<ItemComponent>(out var itemComp, _factory)
                    && _prototypes.TryIndex(itemComp.Size, out var size)
                    && size.Weight >= large;
                slot = _layout.WeaponSlot(big ? LoadoutKitWeapon.Primary : LoadoutKitWeapon.Secondary); // #Cythisiax Edited - the slot says which weapon it holds

                // #Cythisiax Fixed - a big blade could only go in the primary spot, so a tribal sword and a combat shotgun
                // kept throwing each other out. Melee weapons can go in the other weapon spot too.
                var isGun = item.TryComp<GunComponent>(out _, _factory);
                if (!isGun && _layout.WeaponSlot(big ? LoadoutKitWeapon.Secondary : LoadoutKitWeapon.Primary) is { } otherSlot)
                {
                    _loadouts.Add((proto, otherSlot));
                    _otherHand.Add((proto.ID, otherSlot));
                }
            }
            else if (item.TryComp<ClothingComponent>(out var clothing, _factory))
            {
                foreach (var candidate in _layout.Slots)
                {
                    if (candidate.EquipSlot is { } equip
                        && EquipFlags.TryGetValue(equip, out var flags)
                        && (clothing.Slots & flags) != 0)
                    {
                        slot = candidate.Id;
                        break;
                    }
                }
            }

            slot ??= miscSlot;
            if (slot != null)
                _loadouts.Add((proto, slot));
        }

        _loadouts.Sort((a, b) => string.Compare(LoadoutName(a.Proto), LoadoutName(b.Proto), StringComparison.CurrentCultureIgnoreCase));
    }

    // #Cythisiax Added - loadout categories for the slot sorting. Weapons go in the hands, the vague ones
    // say nothing about the item so it's judged by what it is
    private const string WeaponsCategory = "Weapons";
    private static readonly string[] VagueCategories = { "Roles", "Uncategorized", "Species" };

    // #Cythisiax Added - lighters and anything built on one, the Flippo and engraved Flippo included
    private static readonly string[] LighterBases = { "Lighter", "FlippoLighter" };

    private bool IsLighter(EntityPrototype item)
    {
        foreach (var proto in _prototypes.EnumerateParents<EntityPrototype>(item.ID, true))
        {
            if (LighterBases.Contains(proto.ID))
                return true;
        }

        return false;
    }

    // #Cythisiax Added - the local player's hours per playtime tracker, null before they are known
    private IReadOnlyDictionary<string, TimeSpan>? Playtime()
    {
        return _players.LocalSession is { } session ? _jobRequirements.GetPlayTimes(session) : null;
    }

    // #Cythisiax Added - points a loadout costs, the sum of its Wizden points cost effects
    private int LoadoutCost(string id)
    {
        return _prototypes.TryIndex<LoadoutPrototype>(id, out var proto)
            ? proto.Effects.OfType<PointsCostLoadoutEffect>().Sum(e => e.Cost)
            : 0;
    }

    // #Cythisiax Added - the gear item a loadout hands out, first of its F14 gear list
    private EntProtoId ItemOf(LoadoutPrototype proto)
    {
        return _prototypes.TryIndex<F14LoadoutGearPrototype>(proto.ID, out var gear) && gear.Items.Count > 0
            ? gear.Items[0]
            : default;
    }

    // #Cythisiax Added - the role as it stands with these picks in it, so Wizden's effects (points, job, species)
    // check the same thing the lobby does
    private RoleLoadout RoleFor(IEnumerable<Loadout> picks)
    {
        var role = new RoleLoadout(F14RoleLoadoutExtensions.RoleIdFor(Job.ID)) { Points = _roleProto?.PointsFor(_profile) }; // #Cythisiax Fixed - Charisma counts
        foreach (var pick in picks)
        {
            if (!_prototypes.TryIndex(pick.Prototype, out var proto))
                continue;

            ProtoId<LoadoutGroupPrototype>? group = null;
            foreach (var candidate in _roleProto?.Groups ?? new List<ProtoId<LoadoutGroupPrototype>>())
            {
                if (_prototypes.TryIndex(candidate, out var groupProto) && groupProto.Loadouts.Contains(pick.Prototype))
                {
                    group = candidate;
                    break;
                }
            }

            if (group is not { } groupId)
                continue;

            if (!role.SelectedLoadouts.TryGetValue(groupId, out var list))
            {
                list = new List<Loadout>();
                role.SelectedLoadouts[groupId] = list;
            }

            list.Add(new Loadout { Prototype = pick.Prototype });
            foreach (var effect in proto.Effects)
                effect.Apply(role);
        }

        return role;
    }

    private string LoadoutName(LoadoutPrototype proto)
    {
        return Loc.TryGetString($"loadout-name-{proto.ID}", out var name)
            ? name
            : ItemName(ItemOf(proto));
    }

    #endregion

    // long names go over two lines, anything past that gets cut with dots, the full name is in the tooltip
    private static string ShortName(string name)
    {
        const int width = 15;
        const int maxLines = 2;
        var lines = new List<string>();
        var line = string.Empty;
        foreach (var word in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = line.Length == 0 ? word : line + " " + word;
            if (next.Length <= width)
            {
                line = next;
                continue;
            }

            if (line.Length > 0)
                lines.Add(line);
            line = word;
        }

        if (line.Length > 0)
            lines.Add(line);

        var cut = lines.Count > maxLines;
        if (cut)
            lines = lines.GetRange(0, maxLines);

        for (var i = 0; i < lines.Count; i++)
        {
            var last = i == lines.Count - 1;
            if (lines[i].Length > width || last && cut)
                lines[i] = lines[i][..Math.Min(lines[i].Length, width - 1)].TrimEnd() + "…";
        }

        return string.Join("\n", lines);
    }

    private string ItemName(string id)
    {
        return _prototypes.TryIndex<EntityPrototype>(id, out var proto) ? proto.Name : id;
    }

}
