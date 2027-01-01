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
/// Handles NCR prisoner bracelet lock enforcement, rescue cutting with emote broadcast,
/// and unique key generation when a bracelet is crafted.
/// </summary>
public sealed partial class NCRPrisonerBraceletSystem : EntitySystem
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

        SubscribeLocalEvent<NCRPrisonerBraceletComponent, BeingUnequippedAttemptEvent>(OnUnequippingAttempt);
        SubscribeLocalEvent<NCRPrisonerBraceletComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<NCRPrisonerBraceletComponent, NCRPrisonerBraceletCutDoAfterEvent>(OnBraceletCut);
        SubscribeLocalEvent<NCRPrisonerBraceletComponent, ConstructionCompletedEvent>(OnConstructionCompleted);
    }

    private void OnUnequippingAttempt(Entity<NCRPrisonerBraceletComponent> ent, ref BeingUnequippedAttemptEvent args)
    {
        if (args.Equipment != ent.Owner)
            return;

        if (!TryComp<LockComponent>(ent, out var lockComp) || !lockComp.Locked)
            return;

        // NCR officers (Lieutenant, Ranger) and holders of the paired bracelet key may remove it.
        if (_lock.CanToggleLock((ent, lockComp), args.User) &&
            (!lockComp.UseAccess || _lock.HasUserAccess((ent, lockComp), args.User)))
            return;

        args.Cancel();
    }

    private void OnInteractUsing(Entity<NCRPrisonerBraceletComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryComp<LockComponent>(ent, out var lockComp) || !lockComp.Locked)
            return;

        // Rescue path: cut open the bracelet with wire cutters or another cutting tool.
        var started = _tools.UseTool(args.Used, args.User, ent, ent.Comp.CutUnlockTime, ent.Comp.CutToolQuality,
            new NCRPrisonerBraceletCutDoAfterEvent());

        if (started)
        {
            // Broadcast a visible emote so bystanders know the cut is in progress.
            var wearer = Transform(ent.Owner).ParentUid;
            if (Exists(wearer) && wearer != args.User && HasComp<MobStateComponent>(wearer))
            {
                var wearerName = Identity.Entity(wearer, EntityManager);
                _chat.TrySendInGameICMessage(args.User,
                    Loc.GetString("misfits-chat-prisoner-bracelet-removing", ("target", wearerName)),
                    InGameICChatType.Emote, ChatTransmitRange.Normal, ignoreActionBlocker: true);
            }
        }

        args.Handled = started;
    }

    private void OnBraceletCut(Entity<NCRPrisonerBraceletComponent> ent, ref NCRPrisonerBraceletCutDoAfterEvent args)
    {
        if (args.Cancelled)
            return;

        if (!TryComp<LockComponent>(ent, out var lockComp) || !lockComp.Locked)
            return;

        _lock.Unlock(ent, args.User, lockComp);
    }

    private void OnConstructionCompleted(Entity<NCRPrisonerBraceletComponent> ent, ref ConstructionCompletedEvent args)
    {
        if (ent.Comp.GeneratedKey || args.UserUid == null)
            return;

        if (ent.Comp.RandomKeyMin > ent.Comp.RandomKeyMax)
            return;

        // Stamp a unique runtime access tag onto the crafted bracelet and produce a matching key in the crafter's hand.
        var randomKey = _random.Next(ent.Comp.RandomKeyMin, ent.Comp.RandomKeyMax + 1);
        var accessTag = $"{ent.Comp.RandomAccessPrefix}{randomKey}";

        var reader = EnsureComp<AccessReaderComponent>(ent);
        _accessReader.TryAddAccess((ent, reader), new HashSet<ProtoId<AccessLevelPrototype>> { accessTag }); // #Cythisiax Edited - Wizden API: AccessLists is write-restricted

        var key = Spawn(ent.Comp.KeyPrototype, _transform.GetMapCoordinates(args.UserUid.Value));
        var keyAccess = EnsureComp<AccessComponent>(key);
        keyAccess.Tags.Clear();
        keyAccess.Tags.Add(accessTag);
        Dirty(key, keyAccess);

        _meta.SetEntityName(key, $"prisoner bracelet key #{randomKey}");
        _hands.PickupOrDrop(args.UserUid.Value, key);

        ent.Comp.GeneratedKey = true;
        Dirty(ent);
    }
}
