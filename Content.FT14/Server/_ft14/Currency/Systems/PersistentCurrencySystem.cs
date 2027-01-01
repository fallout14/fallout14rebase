// #Misfits Change - Persistent currency system
using System.IO;
using System.Text.Json;
using Content.Server.Chat.Managers;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Mind;
using Content.Server.Stack; // #Cythisiax Added - for SpawnMultiple
using Content.Shared._ft14.Currency;
using Content.Shared._ft14.Currency.Components;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.NameIdentifier;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.ContentPack;
using Robust.Shared.Player;

namespace Content.Server._ft14.Currency.Systems;

/// <summary>
/// Handles consuming currency items and adding them to a player's persistent balance.
/// </summary>
public sealed partial class PersistentCurrencySystem : EntitySystem
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IResourceManager _resourceManager = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private StackSystem _stack = default!; // #Cythisiax Changed - server stack system for SpawnMultiple
    [Dependency] private MindSystem _mind = default!;

    // #Misfits Change - Sawmill for wallet logging
    private ISawmill _log = default!;

    // #Cythisiax Added - bodies with a load already waiting on the database, so a second load can't land late and undo a deposit
    private readonly HashSet<EntityUid> _loading = new();

    /// <summary>
    /// Maps CurrencyType to the entity prototype ID to spawn when withdrawing.
    /// </summary>
    private static readonly Dictionary<CurrencyType, string> CurrencyPrototypes = new()
    {
        { CurrencyType.Bottlecaps, "N14CurrencyCap" },
        // #Misfits Change - NCRDollars, LegionDenarii, and PrewarMoney are now tracked persistently again
        { CurrencyType.NCRDollars, "N14CurrencyNCRDollar" },
        { CurrencyType.LegionDenarii, "N14CurrencyLegionDenarius" },
        { CurrencyType.PrewarMoney, "N14CurrencyPrewar" },
    };

    // #Nuclear14 Add - display names for chat/wallet messages, keyed by currency type
    private static readonly Dictionary<CurrencyType, string> CurrencyDisplayNames = new()
    {
        { CurrencyType.Bottlecaps, "Bottlecaps" },
        { CurrencyType.NCRDollars, "NCR Dollars" },
        { CurrencyType.LegionDenarii, "Legion Denarii" },
        { CurrencyType.PrewarMoney, "Pre-War Money" },
    };

    public override void Initialize()
    {
        base.Initialize();

        // #Misfits Change - initialise the sawmill before any other setup
        _log = Logger.GetSawmill("persistent_currency");

        // #Cythisiax Removed - deposit in hand, wallet open, HUD button and withdraw handlers are gone, the ATM does all that now
        SubscribeLocalEvent<PersistentCurrencyComponent, PlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<PersistentCurrencyComponent, ComponentShutdown>(OnCurrencyShutdown);

        // #Misfits Fix - Use PlayerSpawnCompleteEvent to load currency; ComponentStartup and
        // PlayerAttachedEvent fire before mind attachment so TryGetMind always fails.
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawnComplete);

        // One-time migration from legacy JSON file to database
        MigrateJsonToDatabase();
    }

    // #Cythisiax Changed - made public so the ATM system can use it
    public int GetBalance(PersistentCurrencyComponent comp, CurrencyType type)
    {
        // #Misfits Tytos Change - Bottlecaps, NCR Dollars, Legion Denarii, and Pre-War Money are all tracked persistently
        return type switch
        {
            CurrencyType.Bottlecaps => comp.Bottlecaps,
            CurrencyType.NCRDollars => comp.NcrDollars,
            CurrencyType.LegionDenarii => comp.LegionDenarii,
            CurrencyType.PrewarMoney => comp.PrewarMoney,
            _ => 0,
        };
    }

    // #Cythisiax Changed - made public so the ATM system can use it
    public void SetBalance(PersistentCurrencyComponent comp, CurrencyType type, int value)
    {
        // #Misfits Change - Bottlecaps, NCR Dollars, Legion Denarii, and Pre-War Money are all tracked persistently -Tytos
        switch (type)
        {
            case CurrencyType.Bottlecaps:
                comp.Bottlecaps = value;
                break;
            case CurrencyType.NCRDollars:
                comp.NcrDollars = value;
                break;
            case CurrencyType.LegionDenarii:
                comp.LegionDenarii = value;
                break;
            case CurrencyType.PrewarMoney:
                comp.PrewarMoney = value;
                break;
        }
    }

    // #Cythisiax Added - true only when the wallet loaded fine and knows who owns it, so saving is safe
    public bool IsReady(PersistentCurrencyComponent comp)
    {
        return comp.Loaded && !comp.LoadFailed && comp.UserId != null && comp.CharacterName != null;
    }

    // #Cythisiax Added - lets the ATM kick off a load when the spawn one got missed, it does nothing if it's already loaded
    public void TryLoad(EntityUid uid, PersistentCurrencyComponent comp, ICommonSession session)
    {
        LoadCurrencyAsync(uid, comp, session);
    }

    // #Cythisiax Added - marks the wallet changed and saves it if it's safe to
    public void Commit(EntityUid uid, PersistentCurrencyComponent comp)
    {
        Dirty(uid, comp);

        if (IsReady(comp))
            SaveCurrency(comp.UserId!, comp.CharacterName!, comp);
    }

    // #Cythisiax Added - looks through the hands for a currency item and works out how much it's worth
    public bool TryGetHeldCurrency(EntityUid user, out EntityUid item, out CurrencyType type, out int amount)
    {
        item = default;
        type = default;
        amount = 0;

        foreach (var held in _hands.EnumerateHeld(user))
        {
            // #Cythisiax Fixed - a stack already queued for deletion was spent this tick, don't count it again (dupe)
            if (TerminatingOrDeleted(held) || EntityManager.IsQueuedForDeletion(held))
                continue;

            if (!TryComp<ConsumableCurrencyComponent>(held, out var currency))
                continue;

            if (!CurrencyPrototypes.ContainsKey(currency.CurrencyType))
                continue;

            var count = 1;
            if (TryComp<StackComponent>(held, out var stack))
                count = stack.Count;

            item = held;
            type = currency.CurrencyType;
            amount = currency.ValuePerUnit * count;
            return true;
        }

        return false;
    }

    // #Cythisiax Added - nice name of a currency for messages
    public string GetDisplayName(CurrencyType type)
    {
        return CurrencyDisplayNames.GetValueOrDefault(type, type.ToString());
    }

    // #Cythisiax Added - spawns cash at the user and tries to put it in their hands, big piles are split by stack size
    public bool TrySpawnCurrency(EntityUid user, CurrencyType type, int amount)
    {
        if (amount <= 0 || !CurrencyPrototypes.TryGetValue(type, out var protoId))
            return false;

        var spawned = _stack.SpawnMultipleAtPosition((EntProtoId) protoId, amount, Transform(user).Coordinates);
        foreach (var ent in spawned)
        {
            _hands.TryPickupAnyHand(user, ent);
        }

        return true;
    }

    // #Misfits Fix - Load currency on spawn, when mind is guaranteed to be ready.
    private void OnPlayerSpawnComplete(PlayerSpawnCompleteEvent args)
    {
        // #Misfits Fix - EnsureComp (mirrors PersistentPlayerDataSystem) so ANY player species
        // mob gets a wallet, even if its prototype forgot to declare PersistentCurrency.
        // Previously TryComp silently skipped e.g. the C-27 chassis (inherits BaseMobSpecies,
        // not BaseMobSpeciesOrganic), so its balance was never loaded or saved between rounds.
        var comp = EnsureComp<PersistentCurrencyComponent>(args.Mob);

        if (args.Player.AttachedEntity == args.Mob)
            LoadCurrencyAsync(args.Mob, comp, args.Player);
    }

    private void OnCurrencyShutdown(Entity<PersistentCurrencyComponent> ent, ref ComponentShutdown args)
    {
        // #Misfits Fix - Flush the balance to the DB on entity deletion so the wallet is never
        // lost at round end, even if the last change didn't trigger an explicit SaveCurrency.
        // Mirrors PersistentPlayerDataSystem.OnShutdown.
        // #Cythisiax Fixed - also skips when the load failed so zeros never get saved over the real row
        if (ent.Comp.Loaded && !ent.Comp.LoadFailed && ent.Comp.UserId != null && ent.Comp.CharacterName != null)
            SaveCurrency(ent.Comp.UserId, ent.Comp.CharacterName, ent.Comp);
    }

    private void OnPlayerAttached(Entity<PersistentCurrencyComponent> ent, ref PlayerAttachedEvent args)
    {
        // Handles reconnects and late-attachment; LoadCurrencyAsync is idempotent (checks Loaded)
        LoadCurrencyAsync(ent, ent.Comp, args.Player);
    }

    private async void LoadCurrencyAsync(EntityUid uid, PersistentCurrencyComponent comp, ICommonSession session)
    {
        if (comp.Loaded)
            return;

        if (!_mind.TryGetMind(uid, out _, out var mind))
            return;

        var characterName = mind.CharacterName;
        if (string.IsNullOrEmpty(characterName))
            return;

        characterName = SaveName(uid, characterName);

        // #Cythisiax Fixed - only one load at a time per body
        if (!_loading.Add(uid))
            return;

        comp.UserId = session.UserId.ToString();
        comp.CharacterName = characterName;

        var playerId = session.UserId.UserId;

        try
        {
            var row = await _db.GetCharacterCurrencyAsync(playerId, characterName);

            // #Cythisiax Fixed - the body can be gone by the time the database answers
            if (Deleted(uid) || !Exists(uid))
                return;

            comp.Bottlecaps = row?.Bottlecaps ?? 0;
            comp.NcrDollars = row?.NcrDollars ?? 0; // #Cythisiax Add
            comp.Silver = row?.Silver ?? 0; // #Cythisiax Add
            comp.Gold = row?.Gold ?? 0; // #Cythisiax Add
            comp.LegionDenarii = row?.LegionDenarii ?? 0; // #Nuclear14 Add
            comp.PrewarMoney = row?.PrewarMoney ?? 0; // #Nuclear14 Add
        }
        catch (Exception ex)
        {
            _log.Error($"Failed to load currency for {characterName}: {ex}");

            // #Cythisiax Fixed - was marking the wallet loaded with zeros which then got saved over the real money
            if (!Deleted(uid) && Exists(uid))
            {
                comp.LoadFailed = true;
                Dirty(uid, comp);
            }

            return;
        }
        finally
        {
            _loading.Remove(uid);
        }

        comp.LoadFailed = false; // #Cythisiax Fixed - a retry that works clears the old failure
        comp.Loaded = true;
        Dirty(uid, comp);
    }

    public string SaveName(EntityUid body, string characterName)
    {
        if (!TryComp<NameIdentifierComponent>(body, out var identifier) || identifier.FullIdentifier.Length == 0)
            return characterName;

        var suffix = $" {identifier.FullIdentifier}";
        return characterName.EndsWith(suffix, StringComparison.Ordinal)
            ? characterName[..^suffix.Length]
            : characterName;
    }

    private void SaveCurrency(string userId, string characterName, PersistentCurrencyComponent comp)
    {
        if (!Guid.TryParse(userId, out var playerId))
            return;

        _db.UpsertCharacterCurrencyAsync(playerId, characterName, comp.Bottlecaps,
            comp.NcrDollars, comp.Silver, comp.Gold, comp.LegionDenarii, comp.PrewarMoney); // #Cythisiax Add - multi-currency
    }

    // ── One-time JSON → database migration ─────────────────────────────────────

    private async void MigrateJsonToDatabase()
    {
        var userDataPath = _resourceManager.UserData.RootDir ?? ".";
        var jsonPath = Path.Combine(userDataPath, "currency_data.json");

        if (!File.Exists(jsonPath))
            return;

        try
        {
            var json = File.ReadAllText(jsonPath);
            var data = JsonSerializer.Deserialize<Dictionary<string, LegacyCurrencyData>>(json);

            if (data == null || data.Count == 0)
            {
                File.Move(jsonPath, jsonPath + ".migrated");
                return;
            }

            _log.Info($"Migrating {data.Count} currency records from JSON to database...");

            foreach (var (_, record) in data)
            {
                if (string.IsNullOrEmpty(record.UserId) || !Guid.TryParse(record.UserId, out var pid))
                    continue;

                await _db.UpsertCharacterCurrencyAsync(pid, record.CharacterName, record.Bottlecaps); // #Cythisiax - multi-currency migration (legacy records only have caps)
            }

            File.Move(jsonPath, jsonPath + ".migrated");
            _log.Info("Currency JSON migration complete.");
        }
        catch (Exception ex)
        {
            _log.Error($"Failed to migrate currency_data.json to database: {ex}");
        }
    }
}

/// <summary>
/// Legacy JSON data model for one-time migration from currency_data.json.
/// </summary>
internal sealed partial class LegacyCurrencyData
{
    public string UserId { get; set; } = string.Empty;
    public string CharacterName { get; set; } = string.Empty;
    public int Bottlecaps { get; set; }
}
