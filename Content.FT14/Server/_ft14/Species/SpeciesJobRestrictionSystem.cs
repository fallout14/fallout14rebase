// #Cythisiax Added - server side of the fork's species gates, on Wizden's job-gating events (as JobWhitelistSystem).
// A species with RestrictedJobs may only take those jobs and the robot slots that offer its body; a
// WhitelistRequired species may take no job unless the player is whitelisted for its JobWhitelistUnlock. Independent
// of role timers and the role-whitelist cvar, as in the fork, where these checks were not tied to either.
using Content.Server.GameTicking.Events;
using Content.Server.Players.JobWhitelist;
using Content.Server.Preferences.Managers;
using Content.Server.Station.Events;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Server._ft14.Species;

public sealed partial class SpeciesJobRestrictionSystem : EntitySystem
{
    [Dependency] private JobWhitelistManager _jobWhitelist = default!;
    [Dependency] private IServerPreferencesManager _prefs = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<StationJobsGetCandidatesEvent>(OnGetCandidates);
        SubscribeLocalEvent<IsRoleAllowedEvent>(OnIsRoleAllowed);
        SubscribeLocalEvent<GetDisallowedJobsEvent>(OnGetDisallowedJobs);
    }

    /// <summary>
    /// False when the player's selected character's species forbids this job.
    /// </summary>
    public bool IsJobAllowed(NetUserId player, ProtoId<JobPrototype> job)
    {
        if (!_prefs.TryGetCachedPreferences(player, out var prefs)
            || prefs.SelectedCharacter is not HumanoidCharacterProfile profile
            || !_proto.TryIndex<SpeciesPrototype>(profile.Species, out var species))
        {
            return true;
        }

        if (species.WhitelistRequired
            && (species.JobWhitelistUnlock is not { } unlock || !_jobWhitelist.IsWhitelisted(player, unlock)))
        {
            return false;
        }

        return JobRequirements.SpeciesMayTakeJob(species, job, _proto);
    }

    private void OnGetCandidates(ref StationJobsGetCandidatesEvent ev)
    {
        for (var i = ev.Jobs.Count - 1; i >= 0; i--)
        {
            if (!IsJobAllowed(ev.Player, ev.Jobs[i]))
                ev.Jobs.RemoveAt(i);
        }
    }

    private void OnIsRoleAllowed(ref IsRoleAllowedEvent ev)
    {
        if (ev.Jobs is null)
            return;

        foreach (var job in ev.Jobs)
        {
            if (!IsJobAllowed(ev.Player.UserId, job))
                ev.Cancelled = true;
        }
    }

    private void OnGetDisallowedJobs(ref GetDisallowedJobsEvent ev)
    {
        foreach (var job in _proto.EnumeratePrototypes<JobPrototype>())
        {
            if (!IsJobAllowed(ev.Player.UserId, job.ID))
                ev.Jobs.Add(job.ID);
        }
    }
}
