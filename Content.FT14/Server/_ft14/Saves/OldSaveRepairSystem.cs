// #Cythisiax Added - this whole file. Bunkers and market listings saved by the old EE server hold a few parts this
// codebase can't read. The engine deletes any item with one, so they're taken out before loading and the item gets its
// normal values back instead.
using System.Linq;
using Content.Shared.Tag;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;

namespace Content.Server._ft14.Saves;

public sealed partial class OldSaveRepairSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;

    // a part with none of this written down can only be read if the item's own prototype has it
    private static readonly Dictionary<string, string> NeededFields = new()
    {
        ["MeleeWeapon"] = "damage",
        ["EmitSoundOnCollide"] = "sound",
        ["Construction"] = "node",
        ["Stack"] = "stackType",
    };

    /// <summary>
    /// Returns the save text without the parts of the old server's saves that can't be read here.
    /// </summary>
    public string Repair(string yaml)
    {
        var migration = new BeforeEntityReadEvent();
        RaiseLocalEvent(migration);

        var lines = yaml.Split('\n');
        var kept = new List<string>(lines.Length);
        EntityPrototype? proto = null;
        var removed = false;
        var here = ItemsStillThere(lines, migration.DeletedPrototypes);

        for (var i = 0; i < lines.Length;)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.StartsWith("- proto: "))
            {
                var id = line["- proto: ".Length..].Trim().Trim('"', '\'');
                if (migration.RenamedPrototypes.TryGetValue(id, out var renamed))
                    id = renamed;
                removed = migration.DeletedPrototypes.Contains(id);
                proto = null;
                if (id.Length > 0 && !removed)
                    _proto.TryIndex(id, out proto);
            }

            if (!line.StartsWith("    - type: "))
            {
                kept.Add(lines[i++]);
                continue;
            }

            // one part of an item: its "- type:" line and everything further in than that
            var end = i + 1;
            while (end < lines.Length && Indent(lines[end]) > 4)
                end++;

            var type = line["    - type: ".Length..].Trim();
            if (type == "Painted" && lines[i..end].Any(l => l.TrimStart() is var f && (f.StartsWith("color:") || f.StartsWith("enabled:"))))
            {
                lines[i] = lines[i].Replace("- type: Painted", "- type: PaintedObject");
                type = "PaintedObject";
            }

            RepairPart(lines, i, end, type, proto, removed, here, kept);
            i = end;
        }

        return string.Join('\n', kept);
    }

    private void RepairPart(string[] lines, int start, int end, string type, EntityPrototype? proto, bool removed, HashSet<string> here, List<string> kept)
    {
        // the item itself is gone from the game: the engine drops it, but only if it gets past reading it
        if (removed && type is not ("Transform" or "MetaData"))
            return;

        var mark = kept.Count;
        var needed = NeededFields.GetValueOrDefault(type);
        var hasNeeded = needed == null || proto != null && proto.Components.ContainsKey(type);
        kept.Add(lines[start]);

        for (var i = start + 1; i < end;)
        {
            var next = i + 1;
            while (next < end && (Indent(lines[next]) > 6 || lines[next].StartsWith("      - ")))
                next++;

            var field = lines[i].Trim();
            if (type == "Tag" && field == "tags:")
            {
                KeepKnownTags(lines, i, next, kept);
                i = next;
                continue;
            }

            if (type == "ToggleableClothing" && field == "clothingUids:")
            {
                KeepPiecesStillThere(lines, i, next, here, kept);
                i = next;
                continue;
            }

            if (!IsUnreadable(type, field, lines, i + 1, next))
            {
                hasNeeded |= needed != null && field.StartsWith(needed + ":");
                for (; i < next; i++)
                    kept.Add(lines[i]);
            }

            i = next;
        }

        if (!hasNeeded)
            kept.RemoveRange(mark, kept.Count - mark);
    }

    // tags the game no longer has are left out, and the list with them if nothing else is in it
    private void KeepKnownTags(string[] lines, int start, int end, List<string> kept)
    {
        var known = lines[(start + 1)..end]
            .Where(l => _proto.HasIndex<TagPrototype>(l.Trim().TrimStart('-').Trim().Trim('"', '\'')))
            .ToList();
        if (known.Count == 0)
            return;

        kept.Add(lines[start]);
        kept.AddRange(known);
    }

    // a suit that still points at a piece that's gone can't be sent to players: every try throws, and that player and
    // the replay stop getting the world
    private static void KeepPiecesStillThere(string[] lines, int start, int end, HashSet<string> here, List<string> kept)
    {
        var pieces = lines[(start + 1)..end].Where(l => here.Contains(l.Split(':')[0].Trim())).ToList();
        if (pieces.Count == 0)
            return;

        kept.Add(lines[start]);
        kept.AddRange(pieces);
    }

    // the numbers of the saved items that will exist once the save is loaded
    private static HashSet<string> ItemsStillThere(string[] lines, HashSet<string> deleted)
    {
        var here = new HashSet<string>();
        var gone = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("- proto: "))
                gone = deleted.Contains(line["- proto: ".Length..].Trim().Trim('"', '\''));
            else if (!gone && line.StartsWith("  - uid: "))
                here.Add(line["  - uid: ".Length..].Trim());
        }

        return here;
    }

    private static bool IsUnreadable(string type, string field, string[] lines, int start, int end)
    {
        // damage written with nothing in it
        if (end - start == 2 && lines[start].Trim() == "types: null" && lines[start + 1].Trim() == "groups: null")
            return true;

        return type switch
        {
            // the whole reagent instead of its name
            "TransformableContainer" => field == "currentReagent:",
            // jobs left in the queue, in the old format
            "Lathe" => field == "queue:" && !lines[start..end].Any(l => l.Contains("recipe:")),
            // who had its window open back then. Nobody does now, and an empty entry still counts as open
            "UserInterface" => field == "actors:",
            "FaxMachine" => field == "destinationAddress: fax_virtual_command",
            _ => false,
        };
    }

    // blank lines count as further in, they belong to whatever they're in the middle of
    private static int Indent(string line)
    {
        var trimmed = line.TrimEnd('\r');
        var body = trimmed.TrimStart(' ');
        return body.Length == 0 ? int.MaxValue : trimmed.Length - body.Length;
    }
}
