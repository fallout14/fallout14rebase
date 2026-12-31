using Content.Shared.Chemistry.Components;
using Content.Shared.Friends.Components;
using Content.Shared.Interaction.Events;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Popups;
using Content.Shared.Timing.Components;
using Content.Shared.Timing.Systems;

namespace Content.Shared.Friends.Systems;

public sealed partial class PettableFriendSystem : EntitySystem
{
    [Dependency] private NpcFactionSystem _factionSystem = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private UseDelaySystem _useDelay = default!;

    [Dependency] private EntityQuery<NpcFactionMemberComponent> _factionQuery = default!;
    [Dependency] private EntityQuery<UseDelayComponent> _useDelayQuery = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PettableFriendComponent, UseInHandEvent>(OnUseInHand);
        SubscribeLocalEvent<PettableFriendComponent, GotRehydratedEvent>(OnRehydrated);
    }

    private void OnUseInHand(Entity<PettableFriendComponent> ent, ref UseInHandEvent args)
    {
        var (uid, comp) = ent;
        var user = args.User;
        if (args.Handled || !_factionQuery.TryComp(uid, out var factionComp))
            return;

        Entity<NpcFactionMemberComponent?> self = (uid, factionComp);
        if (!_factionSystem.IsIgnored(self, user))
        {
            // you have made a new friend :)
            _popup.PopupEntity(Loc.GetString(comp.SuccessString, ("target", uid)), user, user);
            _factionSystem.IgnoreEntity(self, user);
            args.Handled = true;
            return;
        }

        if (_useDelayQuery.TryComp(uid, out var useDelay) && !_useDelay.TryResetDelay((uid, useDelay), true))
            return;

        _popup.PopupEntity(Loc.GetString(comp.FailureString, ("target", uid)), user, user);
    }

    private void OnRehydrated(Entity<PettableFriendComponent> ent, ref GotRehydratedEvent args)
    {
        // can only pet before hydrating, after that the fish cannot be negotiated with
        if (!TryComp<NpcFactionMemberComponent>(ent, out var comp))
            return;

        foreach (var ignored in comp.ExceptionalIgnored)
        {
            _factionSystem.IgnoreEntity(args.Target, ignored);
        }
    }
}
