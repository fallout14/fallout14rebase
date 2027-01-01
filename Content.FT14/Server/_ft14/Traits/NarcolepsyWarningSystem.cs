using Content.Server.Chat.Managers;
using Content.Shared.Bed.Sleep;
using Content.Shared.Chat;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Traits.Assorted;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._ft14.Traits;

public sealed partial class NarcolepsyWarningSystem : EntitySystem
{
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    private static readonly TimeSpan WarningTime = TimeSpan.FromSeconds(20);
    private const int WarningCount = 5;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<NarcolepsyComponent, ActorComponent>();
        while (query.MoveNext(out var uid, out var narcolepsy, out var actor))
        {
            var remaining = narcolepsy.NextIncidentTime - _timing.CurTime;
            if (remaining <= TimeSpan.Zero || remaining > WarningTime)
                continue;

            if (HasComp<SleepingComponent>(uid) || _mobState.IsDead(uid))
                continue;

            var warning = EnsureComp<NarcolepsyWarningComponent>(uid);
            if (warning.WarnedFor == narcolepsy.NextIncidentTime)
                continue;

            warning.WarnedFor = narcolepsy.NextIncidentTime;

            var message = Loc.GetString($"narcolepsy-warning-popup-{_random.Next(1, WarningCount + 1)}");
            _popup.PopupEntity(message, uid, uid, PopupType.MediumCaution);
            _chat.ChatMessageToOne(ChatChannel.Notifications, message, message, uid, false, actor.PlayerSession.Channel, Color.IndianRed);
        }
    }
}
