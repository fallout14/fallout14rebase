// #Astra Added - AI mobs remember their post and where they were last hit from, and a hit wakes a sleeping mob
using System.Diagnostics.CodeAnalysis;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators;
using Content.Shared._ft14.NPC;
using Content.Shared._ft14.PowerArmor.Frame;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC;
using Content.Shared.NPC.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._ft14.NPC;

/// <summary>
/// Three small jobs for mobs with HTN and <see cref="Content.Shared._ft14.NPC.ProximityNPCComponent"/>:
/// <list type="bullet">
/// <item>writes the spot the mob was map initialised at to its blackboard, the post NPCReturnToPostCompound walks back to</item>
/// <item>a hit from a player wakes it and keeps it awake for a while, even with no player in wake range</item>
/// <item>writes where that hit came from to its blackboard, the spot NPCGoToAttackerCompound walks to</item>
/// </list>
/// The mob does not need NPCRetaliation for any of this.
/// Everything the mob remembers is on its HTN blackboard, under the keys below. There is no component for it.
/// </summary>
public sealed partial class AwarenessNPCSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private DownedGraceSystem _grace = default!;
    [Dependency] private HTNSystem _htn = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private PowerArmorTargetSystem _powerArmor = default!;
    [Dependency] private ProximityNPCSystem _proximity = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    /// <summary>
    /// Blackboard key for the post, an <see cref="EntityCoordinates"/>.
    /// </summary>
    public const string HomeKey = "HomeCoordinates";

    /// <summary>
    /// Blackboard key for where the last hit came from, an <see cref="EntityCoordinates"/>.
    /// </summary>
    public const string AttackerKey = "AttackerCoordinates";

    /// <summary>
    /// Blackboard key for who hit the mob last, an <see cref="EntityUid"/>. Absent when nobody is remembered.
    /// </summary>
    public const string AttackerEntityKey = "AttackerEntity";

    /// <summary>
    /// Blackboard key for when the mob stops caring where the last hit came from, a <see cref="TimeSpan"/>.
    /// </summary>
    public const string AttackerMemoryEndKey = "AttackerMemoryEnd";

    /// <summary>
    /// Blackboard key for the time until which the proximity sleep leaves the mob awake, a <see cref="TimeSpan"/>.
    /// </summary>
    public const string AwakeUntilKey = "AwakeUntil";

    /// <summary>
    /// Blackboard key, true while a player has the mob as a follower. When they let it go, where it stands becomes its post.
    /// </summary>
    public const string RecruitedKey = "WasRecruited";

    // Bookkeeping of the walk back to the post, see CheckReturn.
    // When the walk last got closer and how far away it was then:
    public const string ReturnProgressTimeKey = "ReturnProgressTime";
    public const string ReturnProgressDistanceKey = "ReturnProgressDistance";
    // When the mob last thought about walking back. A gap means it was busy with something else in between:
    public const string ReturnCheckedTimeKey = "ReturnCheckedTime";
    // Walks back that failed one after the other (no path), and the HTN failure time of the last one counted:
    public const string ReturnFailuresKey = "ReturnFailures";
    public const string ReturnFailureCountedKey = "ReturnFailureCounted";

    /// <summary>
    /// A walk back to the post that gets no closer for this long is given up, and the mob's post becomes where it stands.
    /// Without this a mob whose post can't be reached would ask for a new path about twice a second for as long as it is awake.
    /// </summary>
    private static readonly TimeSpan ReturnStallTime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Getting this many tiles closer counts as progress.
    /// </summary>
    private const float ReturnProgressStep = 2f;

    /// <summary>
    /// A mob plans about twice a second. Longer than this without a check means the walk was interrupted, so the stall clock starts over.
    /// </summary>
    private static readonly TimeSpan ReturnCheckGap = TimeSpan.FromSeconds(3);

    /// <summary>
    /// This many walks back that fail one after the other (no path) and the post is given up at once, without
    /// waiting out <see cref="ReturnStallTime"/>. Each failed walk is a path request.
    /// </summary>
    private const int ReturnMaxFailures = 3;

    private TimeSpan _memory;

    // Mobs whose post moved while they were walking to the old one. Their walk is dropped in Update, never where
    // the post is set: that can be inside the mob's own planning (CheckReturn).
    private readonly List<EntityUid> _rehomed = new();

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_config, AwarenessCVars.AttackerMemory, v => _memory = TimeSpan.FromSeconds(Math.Max(v, 0f)), true);

        SubscribeLocalEvent<ProximityNPCComponent, DamageDealtEvent>(OnDamageDealt);
        SubscribeLocalEvent<ProximityNPCComponent, DisarmedEvent>(OnDisarmed);
    }

    /// <summary>
    /// Called by <see cref="ProximityNPCSystem"/> when a proximity mob is map initialised.
    /// </summary>
    public void SetUp(EntityUid uid)
    {
        if (!TryComp<HTNComponent>(uid, out var htn))
            return;

        SetHome(uid, htn);
    }

    /// <summary>
    /// Makes where the mob stands now the post it returns to.
    /// The key is only ever overwritten, never removed: a plan that walks to it may start at any later time.
    /// </summary>
    public void SetHome(EntityUid uid, HTNComponent htn)
    {
        // Pets, companions, wave attackers: no post, they stand where they are left
        if (HasComp<NPCNoPostComponent>(uid))
            return;

        var xform = Transform(uid);

        if (xform.MapID == MapId.Nullspace)
            return;

        htn.Blackboard.SetValue(HomeKey, _transform.GetMoverCoordinates(uid, xform));

        // Already walking to the old post: steering has the old spot, so that walk has to be dropped
        if (htn.Plan?.CurrentOperator is MoveToOperator { TargetKey: HomeKey })
            _rehomed.Add(uid);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_rehomed.Count == 0)
            return;

        foreach (var uid in _rehomed)
        {
            // Does nothing for a mob that is gone or has no HTN any more
            _htn.ForceReplan(uid);
        }

        _rehomed.Clear();
    }

    /// <summary>
    /// True for the mobs this system looks after: AI mobs that sleep by proximity.
    /// </summary>
    public bool IsAware(EntityUid uid)
    {
        return HasComp<ProximityNPCComponent>(uid) && HasComp<HTNComponent>(uid);
    }

    // The memory only needs a blackboard. Proximity sleep decides who gets a post and who is told of hits, not who can remember.
    private bool TryGetBlackboard(EntityUid uid, [NotNullWhen(true)] out HTNComponent? htn)
    {
        return TryComp(uid, out htn);
    }

    private T? Get<T>(NPCBlackboard blackboard, string key)
    {
        return blackboard.TryGetValue<T>(key, out var value, EntityManager) ? value : default;
    }

    /// <summary>
    /// Called by AwayFromPostPrecondition each time a mob that is away from its post plans.
    /// True if it should walk back. False once the walk has stalled or failed too often, and then where it stands is its post.
    /// </summary>
    public bool CheckReturn(EntityUid uid, float distance)
    {
        if (!TryGetBlackboard(uid, out var htn))
            return true;

        var blackboard = htn.Blackboard;
        var now = _timing.CurTime;

        // A post that can't be reached fails the walk straight away, every time. Three of those in a row and it
        // is given up, without asking for paths until the stall rule below notices.
        if (htn.LastFailureKind == HTNFailureKind.OperatorFailed &&
            htn.LastFailureTime > Get<TimeSpan>(blackboard, ReturnFailureCountedKey) &&
            htn.LastFailedTask?.Operator is MoveToOperator { TargetKey: HomeKey })
        {
            var failures = Get<int>(blackboard, ReturnFailuresKey) + 1;
            blackboard.SetValue(ReturnFailureCountedKey, htn.LastFailureTime);
            blackboard.SetValue(ReturnFailuresKey, failures);

            if (failures >= ReturnMaxFailures)
            {
                blackboard.SetValue(ReturnFailuresKey, 0);
                SetHome(uid, htn);
                return false;
            }
        }

        var fresh = !blackboard.TryGetValue<TimeSpan>(ReturnCheckedTimeKey, out var last, EntityManager) ||
                    now - last > ReturnCheckGap;
        blackboard.SetValue(ReturnCheckedTimeKey, now);

        if (fresh || distance <= Get<float>(blackboard, ReturnProgressDistanceKey) - ReturnProgressStep)
        {
            blackboard.SetValue(ReturnProgressTimeKey, now);
            blackboard.SetValue(ReturnProgressDistanceKey, distance);
            return true;
        }

        if (now - Get<TimeSpan>(blackboard, ReturnProgressTimeKey) < ReturnStallTime)
            return true;

        SetHome(uid, htn);
        return false;
    }

    /// <summary>
    /// Called by AwayFromPostPrecondition when a mob plans while standing at its post: failed walks back count from zero again.
    /// </summary>
    public void AtPost(NPCBlackboard blackboard)
    {
        if (blackboard.ContainsKey(ReturnFailuresKey))
            blackboard.SetValue(ReturnFailuresKey, 0);
    }

    /// <summary>
    /// Called by the proximity sleep sweep for every mob it looks at.
    /// Returns true while the mob should be left awake because it was attacked a moment ago.
    /// </summary>
    public bool SweepCheck(EntityUid uid, bool recruited)
    {
        if (!TryGetBlackboard(uid, out var htn))
            return false;

        var blackboard = htn.Blackboard;
        var wasRecruited = Get<bool>(blackboard, RecruitedKey);

        if (recruited)
        {
            if (!wasRecruited)
                blackboard.SetValue(RecruitedKey, true);
        }
        else if (wasRecruited)
        {
            // Let go by its commander: stay here, as before, and don't walk back to where it was found.
            blackboard.SetValue(RecruitedKey, false);
            SetHome(uid, htn);
        }

        return _timing.CurTime < Get<TimeSpan>(blackboard, AwakeUntilKey);
    }

    /// <summary>
    /// True while the mob still remembers where it was hit from.
    /// </summary>
    public bool RemembersAttacker(EntityUid uid)
    {
        return TryGetBlackboard(uid, out var htn) && RemembersAttacker(htn.Blackboard);
    }

    /// <inheritdoc cref="RemembersAttacker(EntityUid)"/>
    public bool RemembersAttacker(NPCBlackboard blackboard)
    {
        return _timing.CurTime < Get<TimeSpan>(blackboard, AttackerMemoryEndKey);
    }

    /// <summary>
    /// Tells the mob it was attacked by this entity from where the entity stands now.
    /// A player's attack also wakes it and keeps it awake for a while. Another AI mob's attack is only noted by a mob
    /// that is awake already, so two packs with no player near cannot keep each other awake.
    /// Does nothing for mobs without HTN.
    /// </summary>
    public void NoteAttacker(EntityUid uid, EntityUid attacker)
    {
        if (!TryGetBlackboard(uid, out var htn))
            return;

        var xform = Transform(attacker);

        if (xform.MapID == MapId.Nullspace)
            return;

        var byPlayer = IsPlayer(attacker);

        if (!byPlayer && !HasComp<ActiveNPCComponent>(uid))
            return;

        var blackboard = htn.Blackboard;
        var now = _timing.CurTime;
        var remembered = RemembersAttacker(blackboard);

        blackboard.SetValue(AttackerEntityKey, attacker);
        blackboard.SetValue(AttackerMemoryEndKey, now + _memory);
        // Only ever overwritten, never removed, see EndAttackerMemory
        blackboard.SetValue(AttackerKey, _transform.GetMoverCoordinates(attacker, xform));

        if (byPlayer)
        {
            blackboard.SetValue(AwakeUntilKey, now + _memory);
            _proximity.WakeForThreat(uid);
        }

        // Under steady fire one replan is enough, the plan it makes keeps running.
        if (!remembered)
            _htn.Replan(htn);
    }

    /// <summary>
    /// True for a mob a player is in control of, also when the player sits in power armour.
    /// </summary>
    private bool IsPlayer(EntityUid uid)
    {
        uid = _powerArmor.Occupant(uid);
        return HasComp<ActorComponent>(uid) || HasComp<ActorComponent>(_powerArmor.Exposed(uid));
    }

    /// <summary>
    /// Drops the memory of this attacker, if it is the one remembered.
    /// </summary>
    public void ForgetAttacker(EntityUid uid, EntityUid attacker)
    {
        if (!TryGetBlackboard(uid, out var htn) ||
            !htn.Blackboard.TryGetValue<EntityUid>(AttackerEntityKey, out var last, EntityManager) ||
            last != attacker)
        {
            return;
        }

        EndAttackerMemory(htn.Blackboard);
    }

    /// <summary>
    /// Ends the memory of where the last hit came from. Called by EndAttackerMemoryOperator when the walk there is over.
    /// The spot stays on the blackboard on purpose. A plan worked out a moment ago may still start its walk to it,
    /// and MoveToOperator throws if its key is gone. Whether the spot still means anything is decided by the end time only.
    /// </summary>
    public static void EndAttackerMemory(NPCBlackboard blackboard)
    {
        if (blackboard.ContainsKey(AttackerEntityKey))
            blackboard.Remove<EntityUid>(AttackerEntityKey);

        if (blackboard.ContainsKey(AttackerMemoryEndKey))
            blackboard.SetValue(AttackerMemoryEndKey, TimeSpan.Zero);
    }

    /// <summary>
    /// A shove ends a downed-target grace like a hit does, also for packmates that give no grace themselves.
    /// </summary>
    private void OnDisarmed(Entity<ProximityNPCComponent> ent, ref DisarmedEvent args)
    {
        if (args.Source == ent.Owner || TerminatingOrDeleted(args.Source) || !HasComp<HTNComponent>(ent.Owner))
            return;

        _grace.OnDamagedBy(ent.Owner, _powerArmor.Occupant(args.Source));
    }

    private void OnDamageDealt(Entity<ProximityNPCComponent> ent, ref DamageDealtEvent args)
    {
        // Only hits somebody dealt. Fire, radiation and the like have no origin and must not keep a mob awake.
        if (!args.AnyPositive || args.Origin is not { } origin || TerminatingOrDeleted(origin))
            return;

        if (!HasComp<HTNComponent>(ent.Owner))
            return;

        var attacker = _powerArmor.Occupant(origin);

        if (attacker == ent.Owner || !HasComp<MobStateComponent>(attacker))
            return;

        _grace.OnDamagedBy(ent.Owner, attacker);

        if (_faction.IsEntityFriendly(ent.Owner, attacker))
            return;

        NoteAttacker(ent.Owner, attacker);
    }
}
