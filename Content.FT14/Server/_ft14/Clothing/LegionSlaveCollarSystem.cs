// #Misfits Change: Moved from Content.Shared so ChatSystem is accessible for emote broadcasting.
using Content.Server.Chat.Systems;
using Content.Shared._ft14.Clothing;
using Content.Shared._ft14.Construction; // ConstructionCompletedEvent lives in the port's _ft14 namespace
using Content.Shared.Access;
using Content.Shared.Access.Components;
using Content.Shared.Chat;
using Content.Shared.Construction;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Inventory.Events;
using Content.Shared.Lock;
using Content.Shared.Mobs.Components;
using Content.Shared.Tools.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._ft14.Clothing;

/// <summary>
/// Handles slave collar lock enforcement, rescue cutting with emote broadcast,
/// and unique key generation when a collar is crafted.
/// </summary>
public sealed partial class LegionSlaveCollarSystem : EntitySystem
{
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private Content.Shared.Access.Systems.AccessReaderSystem _accessReader = default!; // #Cythisiax Added - AccessLists setter
    [Dependency] private SharedToolSystem _tools = default!;
    [Dependency] private LockSystem _lock = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private ChatSystem _chat = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<LegionSlaveCollarComponent, BeingUnequippedAttemptEvent>(OnUnequippingAttempt);
        SubscribeLocalEvent<LegionSlaveCollarComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<LegionSlaveCollarComponent, LegionSlaveCollarCutDoAfterEvent>(OnCollarCut);
        SubscribeLocalEvent<LegionSlaveCollarComponent, ConstructionCompletedEvent>(OnConstructionCompleted);
    }

    private void OnUnequippingAttempt(Entity<LegionSlaveCollarComponent> ent, ref BeingUnequippedAttemptEvent args)
    {
        if (args.Equipment != ent.Owner)
            return;

        if (!TryComp<LockComponent>(ent, out var lockComp) || !lockComp.Locked)
            return;

        // If the remover holds valid access (Centurion ID, Legion brass key, or paired collar key), allow.
        if (_lock.CanToggleLock((ent, lockComp), args.User) &&
            (!lockComp.UseAccess || _lock.HasUserAccess((ent, lockComp), args.User)))
            return;

        args.Cancel();
    }

    private void OnInteractUsing(Entity<LegionSlaveCollarComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryComp<LockComponent>(ent, out var lockComp) || !lockComp.Locked)
            return;

        // Rescue path: cut open the collar with wire cutters or another cutting tool.
        var started = _tools.UseTool(args.Used, args.User, ent, ent.Comp.CutUnlockTime, ent.Comp.CutToolQuality,
            new LegionSlaveCollarCutDoAfterEvent());

        if (started)
        {
            // Broadcast a visible emote so bystanders know the cut is in progress.
            var wearer = Transform(ent.Owner).ParentUid;
            if (Exists(wearer) && wearer != args.User && HasComp<MobStateComponent>(wearer))
            {
                var wearerName = Identity.Entity(wearer, EntityManager);
                _chat.TrySendInGameICMessage(args.User,
                    Loc.GetString("misfits-chat-slave-collar-removing", ("target", wearerName)),
                    InGameICChatType.Emote, ChatTransmitRange.Normal, ignoreActionBlocker: true);
            }
        }

        args.Handled = started;
    }

    private void OnCollarCut(Entity<LegionSlaveCollarComponent> ent, ref LegionSlaveCollarCutDoAfterEvent args)
    {
        if (args.Cancelled)
            return;

        if (!TryComp<LockComponent>(ent, out var lockComp) || !lockComp.Locked)
            return;

        _lock.Unlock(ent, args.User, lockComp);
    }

    private void OnConstructionCompleted(Entity<LegionSlaveCollarComponent> ent, ref ConstructionCompletedEvent args)
    {
        if (ent.Comp.GeneratedKey || args.UserUid == null)
            return;

        if (ent.Comp.RandomKeyMin > ent.Comp.RandomKeyMax)
            return;

        // Stamp a unique runtime access tag onto the crafted collar and produce a matching key in the crafter's hand.
        var randomKey = _random.Next(ent.Comp.RandomKeyMin, ent.Comp.RandomKeyMax + 1);
        var accessTag = $"{ent.Comp.RandomAccessPrefix}{randomKey}";

        var reader = EnsureComp<AccessReaderComponent>(ent);
        _accessReader.TryAddAccess((ent, reader), new HashSet<ProtoId<AccessLevelPrototype>> { accessTag }); // #Cythisiax Edited - Wizden API: AccessLists is write-restricted

        var key = Spawn(ent.Comp.KeyPrototype, _transform.GetMapCoordinates(args.UserUid.Value));
        var keyAccess = EnsureComp<AccessComponent>(key);
        keyAccess.Tags.Clear();
        keyAccess.Tags.Add(accessTag);
        Dirty(key, keyAccess);

        _meta.SetEntityName(key, $"slave collar key #{randomKey}");
        _hands.PickupOrDrop(args.UserUid.Value, key);

        ent.Comp.GeneratedKey = true;
        Dirty(ent);
    }
}
