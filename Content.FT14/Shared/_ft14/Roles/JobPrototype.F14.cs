// #Cythisiax Added - the fork's job fields, moved out of Wizden's JobPrototype.cs unchanged
using System.Linq;
using Robust.Shared.Prototypes;

namespace Content.Shared.Roles;

public sealed partial class JobPrototype
{
    // #Cythisiax Added - the faction rank this job wears, set in the job yaml (ported from fork JobPrototype.Rank)
    [DataField]
    public Content.Shared._ft14.FactionRank.JobRank? Rank;

    // #Cythisiax Added - a rank that needs you to be whitelisted for another job first, like every Ranger rank needing the Ranger Recruit whitelist. Having this rank's own whitelist also counts
    [DataField]
    public ProtoId<JobPrototype>? RequiredJobWhitelist;

    /// <summary>
    /// Needs a whitelist for any job in each of these department groups. Replaces the job's own whitelist check.
    /// </summary>
    [DataField]
    public List<List<ProtoId<DepartmentPrototype>>> RequiredDepartmentWhitelists = new();

    public bool HasDepartmentWhitelists(IPrototypeManager prototypes, Func<string, bool> isWhitelisted)
    {
        return RequiredDepartmentWhitelists.All(group => group.Any(department =>
            prototypes.Index(department).Roles.Any(role => isWhitelisted(role.Id))));
    }

    // #Cythisiax Added - fork job flags
    /// <summary>False keeps players in this job out of antagonist selection.</summary>
    [DataField]
    public bool CanBeAntag = true;

    /// <summary>A player whitelisted for this job skips its playtime requirements.</summary>
    [DataField]
    public bool JobWhitelistBypassesRoleTimers;

    /// <summary>Hide the job from players who are not whitelisted for it.</summary>
    [DataField]
    public bool HideWithoutJobWhitelist;

    /// <summary>Old fork name for <see cref="HideWithoutJobWhitelist"/>.</summary>
    [DataField]
    public bool HideWithoutWhitelist;

    /// <summary>Players in this job always spawn at its job spawn point, mid-round too (fork AlwaysUseSpawner).</summary>
    [DataField]
    public bool AlwaysUseSpawner;

    // #Cythisiax Added - fork JobPrototype.SpawnLoadout: false (robots, synths, followers) gets no loadout gear, see F14LoadoutGearSystem
    /// <summary>False: the job's players do not get their loadout picks at spawn.</summary>
    [DataField]
    public bool SpawnLoadout = true;

    /// <summary>Hide the job from players who do not meet its playtime requirements.</summary>
    [DataField]
    public bool HideIfPlaytimeRequirementsNotMet;

    // #Cythisiax Added - F14 faction leader jobs, you need your Discord linked to play these (DiscordLinkJobGateSystem)
    /// <summary>Players need a linked Discord account (or enough hours in this job) to play it.</summary>
    [DataField]
    public bool RequiresDiscordLink;
}
