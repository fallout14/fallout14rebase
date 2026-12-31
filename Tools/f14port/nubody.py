#!/usr/bin/env python3
# #Cythisiax Added - F14 port tooling.
"""Rewrite the fork's EE bodies onto Wizden's body system (nubody).

EE bodies are `body` prototypes: a tree of part slots (torso, head, arms...) that hold organ slots, named by
`Body: prototype:` on a mob, with the look coming from `HumanoidAppearance` + `speciesBaseSprites`.
Nubody has no parts or slots: every organ, limbs included, is an entity with an organ category in the body's
one container, spawned from `InitialBody`, and limbs draw themselves through `VisualOrgan`.

What this does, over F14Pending (Content.FT14 is read for ids only):

* mob with `Body: prototype: X` and `HumanoidAppearance`: a generated `F14Appearance<X>` entity (parent
  BaseSpeciesAppearance) carries `InitialBody` + `HumanoidProfile`; the mob parents it and the Wizden species
  base instead of the EE one, and loses `Body`, `HumanoidAppearance` and its EE sprite layer list.
* any other mob with a body: `Body: prototype: X` becomes `Body` + `InitialBody` (internal organs only:
  Wizden animals have no limb organs).
* EE part entities used by humanoid bodies: EE part bases (BaseTorso, BaseLeftArm...) become Wizden organ
  bases (OrganBaseTorso, OrganBaseArmLeft...), they draw their own sprite through `VisualOrgan`, and lose
  `BodyPart` and the other EE part components.
* EE organ entities: get the Wizden organ base for their category as first parent and lose EE organ components.
* species prototypes: `dollPrototype` points at the generated appearance; EE-only fields are dropped.
* doll entities (children of the EE MobHumanDummy/BaseSpeciesDummy) nothing else names are deleted.

Re-runnable: rewritten data no longer matches any rule, and the generated file is merged, not appended.
Writes docs/f14-port/nubody-log.md.
"""

from __future__ import annotations

import argparse
import re
import sys
from collections import Counter, defaultdict
from pathlib import Path

from ruamel.yaml.comments import CommentedMap, CommentedSeq

sys.path.insert(0, str(Path(__file__).parent))
import convert  # noqa: E402
import ready  # noqa: E402

REPO = ready.REPO
PENDING = ready.PENDING_ROOT
LIVE = REPO / "Content.FT14" / "Resources" / "Prototypes"
WIZDEN = REPO / "Resources" / "Prototypes"
OUT_REL = "_ft14/Body/appearances.yml"
LOG = REPO / "docs" / "f14-port" / "nubody-log.md"

stats: Counter = Counter()
notes: dict[str, list[str]] = defaultdict(list)

# EE part bases -> Wizden organ bases (order as Wizden's own species use them)
PART_BASES = {
    "BasePart": ["OrganBaseOrganic"],
    "PartHuman": ["OrganHuman"], "PartAnimal": ["OrganAnimal"],
    "BaseTorso": ["OrganBaseTorsoSexed", "OrganBaseTorso"],
    "BaseHead": ["OrganBaseHeadSexed", "OrganBaseHead"],
    "BaseLeftArm": ["OrganBaseArmLeft"], "BaseRightArm": ["OrganBaseArmRight"],
    "BaseLeftHand": ["OrganBaseHandLeft"], "BaseRightHand": ["OrganBaseHandRight"],
    "BaseLeftLeg": ["OrganBaseLegLeft"], "BaseRightLeg": ["OrganBaseLegRight"],
    "BaseLeftFoot": ["OrganBaseFootLeft"], "BaseRightFoot": ["OrganBaseFootRight"],
}
# EE species mob bases -> Wizden
MOB_BASES = {
    "BaseMobSpeciesOrganic": "BaseSpeciesMobOrganic",
    "BaseMobSpecies": "BaseSpeciesMob",
    "BaseMobHuman": "BaseSpeciesMobOrganic",
    # dolls
    "MobHumanDummy": "AppearanceHuman",
    "BaseSpeciesDummy": "BaseSpeciesAppearance",
}
DOLL_BASES = {"MobHumanDummy", "BaseSpeciesDummy"}
# EE components with no place on a nubody part/organ
PART_DROP = {"BodyPart", "MovementBodyPart", "Gibbable", "Ungibbable"}
ORGAN_DROP = {"Organ", "Eyes", "Heart", "Liver", "Kidneys", "Lungs", "Ears", "Gibbable"}
# Wizden entities the fork used as organs that are no organs on Wizden
ORGAN_SWAPS = {"PositronicBrain": "F14OrganPositronicBrain"}  # a robot brain organ, not the edible human one
# EE organ components (no Wizden component of that name) -> the organ's category
EE_ORGAN_COMPONENTS = {"Eyes": "Eyes", "Heart": "Heart", "Liver": "Liver", "Kidneys": "Kidneys", "Ears": "Ears"}
# EE organ bases -> Wizden
ORGAN_BASES = {"BaseHumanOrgan": "OrganBaseOrganic", "BaseHumanOrganUnGibbable": "OrganBaseOrganic"}
# EE-only prototype kinds this script consumes; they are removed once read
CONSUMED_KINDS = {"body", "speciesBaseSprites", "humanoidBaseSprite", "markingPoints"}
SPECIES_DROP = {"sprites", "markingLimits", "minHeight", "maxHeight", "minWidth", "maxWidth",
                "defaultHeight", "defaultWidth", "sizeVariation"}
CATEGORIES = {"Torso", "Head", "ArmLeft", "ArmRight", "HandRight", "HandLeft", "LegLeft", "LegRight",
              "FootLeft", "FootRight", "Brain", "Eyes", "Tongue", "Appendix", "Ears", "Lungs", "Heart",
              "Stomach", "Liver", "Kidneys"}
ORGAN_ALIASES = {"Lung": "Lungs", "Kidney": "Kidneys", "Eye": "Eyes", "Ear": "Ears"}
EXTERNAL = {"Torso", "Head", "ArmLeft", "ArmRight", "HandRight", "HandLeft", "LegLeft", "LegRight",
            "FootLeft", "FootRight"}


# EE HumanoidVisualLayers base layers -> organ categories
LAYER_CATEGORIES = {"Chest": "Torso", "Head": "Head", "LArm": "ArmLeft", "RArm": "ArmRight", "LHand": "HandLeft",
                    "RHand": "HandRight", "LLeg": "LegLeft", "RLeg": "LegRight", "LFoot": "FootLeft",
                    "RFoot": "FootRight"}
# Wizden's human organs: the body a fork species without its own EE body stood on
HUMAN_ORGANS = {cat: f"OrganHuman{cat}" for cat in sorted(CATEGORIES)}
# Wizden organ bases' default sprite states (head/torso are sexed through SexStateOverrides)
DEFAULT_STATES = {"ArmLeft": "l_arm", "ArmRight": "r_arm", "HandLeft": "l_hand", "HandRight": "r_hand",
                  "LegLeft": "l_leg", "LegRight": "r_leg", "FootLeft": "l_foot", "FootRight": "r_foot"}


SEXED_STATES = {"Head": ("head_m", "head_f"), "Torso": ("torso_m", "torso_f")}


def category(name) -> str:
    cat = convert.organ_category(name)
    return ORGAN_ALIASES.get(cat, cat)


def parents_of(item) -> list[str]:
    p = item.get("parent")
    if p is None:
        return []
    return [str(x) for x in p] if isinstance(p, list) else [str(p)]


def set_parents(item: CommentedMap, parents: list[str]) -> None:
    if len(parents) == 1:
        item["parent"] = parents[0]
    else:
        seq = CommentedSeq(parents)
        seq.fa.set_flow_style()
        item["parent"] = seq


def rsi_states(sprite: str) -> set[str]:
    """State names of an RSI, looked up in the fork's textures first, then Wizden's."""
    import json
    rel = sprite.strip().lstrip("/")
    rel = rel[len("Textures/"):] if rel.startswith("Textures/") else rel
    for root in (REPO / "Content.FT14/Resources/Textures", REPO / "Resources/Textures"):
        meta = root / rel / "meta.json"
        if meta.exists():
            try:
                return {st["name"] for st in json.loads(meta.read_text(encoding="utf-8-sig"))["states"]}
            except (ValueError, KeyError):
                return set()
    return set()


def comp(item, ctype):
    for c in item.get("components") or []:
        if isinstance(c, dict) and c.get("type") == ctype:
            return c
    return None


def drop_comps(item, names, where: str, rule: str) -> list[str]:
    comps = item.get("components")
    if not isinstance(comps, list):
        return []
    gone = [c["type"] for c in comps if isinstance(c, dict) and c.get("type") in names]
    if gone:
        comps[:] = [c for c in comps if not (isinstance(c, dict) and c.get("type") in names)]
        for g in gone:
            stats[f"{rule}: removed {g}"] += 1
    return gone


class Docs:
    """Every prototype file, round-trip loaded, with an id index."""

    def __init__(self):
        self.files: dict[Path, tuple[str, list]] = {}
        self.dirty: set[Path] = set()
        self.ents: dict[str, tuple[Path, CommentedMap]] = {}
        self.bodies: dict[str, tuple[Path, CommentedMap]] = {}
        self.species: list[tuple[Path, CommentedMap]] = []
        self.species_by_id: dict[str, CommentedMap] = {}
        self.base_sprites: dict[str, CommentedMap] = {}
        self.layer_sprites: dict[str, CommentedMap] = {}
        self.wizden_ids: set[str] = set()
        self.text_refs: Counter = Counter()

    def load(self, root: Path, editable: bool):
        for path in sorted(ready.walk_files(root, ".yml")):
            text = ready.read_text(path)
            for word in re.findall(r"[A-Za-z0-9_]+", text):
                self.text_refs[word] += 1
            if not editable:
                continue
            try:
                doc = convert.make_yaml(False).load(text)
            except Exception as exc:  # noqa: BLE001
                notes["Parse failures"].append(f"`{path.relative_to(REPO).as_posix()}`: {exc}".splitlines()[0])
                continue
            if not isinstance(doc, list):
                continue
            self.files[path] = (text, doc)
            for item in doc:
                if not isinstance(item, dict):
                    continue
                kind, pid = item.get("type"), item.get("id")
                if kind == "entity" and pid:
                    self.ents[str(pid)] = (path, item)
                elif kind == "body" and pid:
                    self.bodies[str(pid)] = (path, item)
                elif kind == "species":
                    self.species.append((path, item))
                    self.species_by_id[str(item.get("id"))] = item
                elif kind == "speciesBaseSprites" and pid:
                    self.base_sprites[str(pid)] = item
                elif kind == "humanoidBaseSprite" and pid:
                    self.layer_sprites[str(pid)] = item

    def load_wizden_ids(self):
        for path in ready.walk_files(WIZDEN, ".yml"):
            for m in re.finditer(r"^  id: *([\w-]+)", ready.read_text(path), re.M):
                self.wizden_ids.add(m.group(1))

    def ent(self, pid):
        return self.ents.get(str(pid), (None, None))[1]

    def chain(self, pid, seen=None):
        """The entity and its fork ancestors, nearest first."""
        seen = seen or set()
        item = self.ent(pid)
        if item is None or pid in seen:
            return []
        seen.add(pid)
        out = [item]
        for p in parents_of(item):
            out += self.chain(p, seen)
        return out

    def touch(self, item):
        for path, (_, doc) in self.files.items():
            if any(x is item for x in doc):
                self.dirty.add(path)
                return


def body_organs(docs: Docs, body: CommentedMap, humanoid: bool, where: str) -> CommentedMap:
    organs = CommentedMap()
    for slot, data in (body.get("slots") or {}).items():
        if not isinstance(data, dict):
            continue
        part = data.get("part")
        cat = category(slot)
        if part and humanoid:
            if cat in CATEGORIES:
                organs[cat] = str(part)
            else:
                notes["Bodies"].append(f"{where}: part slot `{slot}` ({part}) has no Wizden organ category; dropped")
        elif part and str(part) not in docs.wizden_ids:
            stats["body: limb parts left out of non-humanoid body"] += 1
        for key, organ in (data.get("organs") or {}).items():
            ocat = category(key)
            if str(organ) in ORGAN_SWAPS:
                notes["Bodies"].append(f"{where}: `{organ}` is no organ on Wizden; uses {ORGAN_SWAPS[str(organ)]}")
                organ = ORGAN_SWAPS[str(organ)]
            if ocat not in CATEGORIES:
                notes["Bodies"].append(f"{where}: organ `{key}` ({organ}) has no Wizden organ category; dropped")
                continue
            organs[ocat] = str(organ)
    return organs


def convert_part(docs: Docs, pid: str, cat: str, where: str, done: set):
    """Put a fork part entity (and its fork part bases) on Wizden organ bases."""
    for item in docs.chain(pid):
        iid = str(item.get("id"))
        if iid in done:
            continue
        done.add(iid)
        parents = parents_of(item)
        if any(p in PART_BASES for p in parents):
            new = []
            for p in parents:
                if p in PART_BASES:
                    new += [x for x in PART_BASES[p] if x not in new]
                elif p == "BaseItem" and "BasePart" in parents:
                    continue  # OrganBase already is an item
                elif p not in new:
                    new.append(p)
            set_parents(item, new)
            stats["part: EE part base -> Wizden organ base"] += 1
            docs.touch(item)
        if drop_comps(item, PART_DROP, where, "part"):
            docs.touch(item)
        containers = comp(item, "ContainerContainer")
        if containers is not None and set((containers.get("containers") or {}).keys()) <= {"bodypart"}:
            item["components"].remove(containers)
            stats["part: removed EE bodypart container"] += 1
            docs.touch(item)
        destructible = comp(item, "Destructible")
        for threshold in (destructible or {}).get("thresholds") or []:
            for i, behavior in enumerate(threshold.get("behaviors") or []):
                if convert.tag_of(behavior) == "GibPartBehavior":
                    threshold["behaviors"][i] = convert.tagged("GibBehavior", [])
                    stats["part: GibPartBehavior -> GibBehavior"] += 1
                    docs.touch(item)
        sprite = comp(item, "Sprite")
        if sprite is not None and sprite.get("sprite") and comp(item, "VisualOrgan") is None:
            vis = CommentedMap([("type", "VisualOrgan"), ("data", CommentedMap([("sprite", sprite["sprite"])]))])
            item["components"].append(vis)
            if cat in EXTERNAL:
                item["components"].append(CommentedMap([
                    ("type", "VisualOrganMarkings"),
                    ("markingData", CommentedMap([("group", "Human")]))]))
            stats["part: added VisualOrgan from its sprite"] += 1
            docs.touch(item)


def convert_organ(docs: Docs, oid: str, cat: str, where: str, done: set):
    if oid in done or oid in docs.wizden_ids:
        return
    done.add(oid)
    item = docs.ent(oid)
    if item is None:
        notes["Bodies"].append(f"{where}: organ `{oid}` not found")
        return
    base = f"OrganBase{cat}"
    chain_ids = {str(x.get("id")) for x in docs.chain(oid)} | set(parents_of(item))
    if base not in chain_ids and not any(str(p).startswith("OrganBase") for p in chain_ids):
        set_parents(item, [base] + parents_of(item))
        stats["organ: Wizden organ base added"] += 1
        docs.touch(item)
    for anc in docs.chain(oid):
        if drop_comps(anc, ORGAN_DROP, where, "organ"):
            docs.touch(anc)
        ps = parents_of(anc)
        if any(p in ORGAN_BASES for p in ps):
            set_parents(anc, list(dict.fromkeys(ORGAN_BASES.get(p, p) for p in ps if p != "BaseItem")))
            stats["organ: EE organ base -> OrganBaseOrganic"] += 1
            docs.touch(anc)


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()

    docs = Docs()
    docs.load(PENDING, editable=True)
    docs.load(LIVE, editable=False)
    docs.load_wizden_ids()
    for path in ready.walk_files(REPO / "F14Pending" / "Resources" / "Maps", ".yml"):
        for word in re.findall(r"[A-Za-z0-9_]+", ready.read_text(path)):
            docs.text_refs[word] += 1

    # once promoted, the generated file lives in Content.FT14: keep merging there, never recreate it pending
    out_path = LIVE / OUT_REL if (LIVE / OUT_REL).exists() else PENDING / OUT_REL
    generated: dict[str, CommentedMap] = {}
    if out_path.exists():
        for item in convert.make_yaml(False).load(ready.read_text(out_path)) or []:
            generated[str(item["id"])] = item
    for item in generated.values():  # swaps decided after an appearance was generated
        organs_map = (comp(item, "InitialBody") or {}).get("organs") or {}
        for cat, oid in list(organs_map.items()):
            if str(oid) in ORGAN_SWAPS:
                organs_map[cat] = ORGAN_SWAPS[str(oid)]
                stats["appearance: non-organ swapped for a Wizden organ"] += 1
    mob_appearance: dict[str, str] = {}
    names_generated: dict[str, tuple[str, list]] = {}
    parts_done: set = set()
    organs_done: set = set()

    for mid, (path, mob) in list(docs.ents.items()):
        body_comp = comp(mob, "Body")
        if body_comp is None or not body_comp.get("prototype"):
            continue
        bid = str(body_comp["prototype"])
        where = f"`{path.relative_to(REPO).as_posix()}` {mid}"
        if bid not in docs.bodies:
            # Wizden has no `body` kind any more, so an id it shares (a species called Monkey) is no body;
            # the EE body was never brought in (vendored EE species): keep an empty Wizden body
            for key in [k for k in body_comp if k != "type"]:
                del body_comp[key]
            notes["Bodies"].append(f"{where}: EE body `{bid}` not in the fork data; Body left without organs")
            stats["mob: unknown EE body -> empty Body"] += 1
            docs.touch(mob)
            continue
        body = docs.bodies[bid][1]
        hum = comp(mob, "HumanoidAppearance")
        organs = body_organs(docs, body, hum is not None, where)
        for cat, oid in organs.items():
            if cat in EXTERNAL:
                convert_part(docs, oid, cat, where, parts_done)
            else:
                convert_organ(docs, oid, cat, where, organs_done)
        if hum is not None:
            aid = f"F14Appearance{bid}"
            app = CommentedMap([
                ("type", "entity"), ("parent", "BaseSpeciesAppearance"), ("id", aid),
                ("categories", CommentedSeq(["HideSpawnMenu"])), ("name", f"{body.get('name', bid)} appearance"),
                ("components", CommentedSeq([
                    CommentedMap([("type", "InitialBody"), ("organs", organs)]),
                    CommentedMap([("type", "HumanoidProfile"), ("species", hum.get("species", "Human"))]),
                ])),
            ])
            app["categories"].fa.set_flow_style()
            generated[aid] = app
            mob_appearance[mid] = aid
            new_parents = [aid]
            for p in parents_of(mob):
                new_parents.append(MOB_BASES.get(p, p))
            if not any(p in MOB_BASES.values() or p.startswith("BaseSpeciesMob") for p in new_parents[1:]):
                new_parents.append("BaseSpeciesMobOrganic")
            set_parents(mob, list(dict.fromkeys(new_parents)))
            mob["components"].remove(body_comp)
            mob["components"].remove(hum)
            sprite = comp(mob, "Sprite")
            if sprite is not None and "layers" in sprite:
                del sprite["layers"]
                notes["Mobs"].append(f"{where}: dropped its EE sprite layer list (Wizden species layers apply)")
            stats["mob: humanoid body -> generated appearance"] += 1
        else:
            idx = mob["components"].index(body_comp)
            mob["components"][idx] = CommentedMap([("type", "Body")])
            mob["components"].insert(idx + 1, CommentedMap([("type", "InitialBody"), ("organs", organs)]))
            stats["mob: body prototype -> InitialBody"] += 1
        docs.touch(mob)

    # bodies no mob names still bring part/organ entities other content may spawn or butcher
    for bid, (path, body) in docs.bodies.items():
        where = f"`{path.relative_to(REPO).as_posix()}` body {bid}"
        for cat, oid in body_organs(docs, body, True, where).items():
            if cat in EXTERNAL:
                convert_part(docs, oid, cat, where, parts_done)
            else:
                convert_organ(docs, oid, cat, where, organs_done)

    # leftovers no body names: EE parts by their BodyPart, EE organs by their organ component
    for oid, (path, item) in list(docs.ents.items()):
        where = f"`{path.relative_to(REPO).as_posix()}` {oid}"
        part = comp(item, "BodyPart")
        if part is not None or set(parents_of(item)) & set(PART_BASES):
            kind = str((part or {}).get("partType", ""))
            sym = str((part or {}).get("symmetry", ""))
            cats = convert.PART_CATEGORIES.get(kind, [])
            cat = next((c for c in cats if not sym or sym == "None" or c.endswith(sym)), cats[0] if cats else "Torso")
            convert_part(docs, oid, cat, where, parts_done)
            continue
        ee_organ = next((c.get("type") for c in item.get("components") or []
                         if isinstance(c, dict) and c.get("type") in EE_ORGAN_COMPONENTS), None)
        if ee_organ is not None:
            convert_organ(docs, oid, EE_ORGAN_COMPONENTS[ee_organ], where, organs_done)

    # humanoid mobs that stood on the EE human body and only brought their own sprites
    for mid, (path, mob) in list(docs.ents.items()):
        hum = comp(mob, "HumanoidAppearance")
        if hum is None or mid in mob_appearance or comp(mob, "Body") is not None:
            continue
        if not set(parents_of(mob)) & {"BaseMobHuman", "BaseMobSpeciesOrganic", "BaseMobSpecies"}:
            continue
        where = f"`{path.relative_to(REPO).as_posix()}` {mid}"
        sid = str(hum.get("species", "Human"))
        sp = docs.species_by_id.get(sid)
        sprites = docs.base_sprites.get(str(sp.get("sprites"))) if sp is not None else None
        organs = CommentedMap((k, v) for k, v in HUMAN_ORGANS.items())
        if sprites is None:
            notes["Mobs"].append(f"{where}: species `{sid}` has no speciesBaseSprites; uses Wizden human organs")
        else:
            for layer, lid in (sprites.get("sprites") or {}).items():
                cat = LAYER_CATEGORIES.get(str(layer))
                base = docs.layer_sprites.get(str(lid))
                if cat is None or base is None or not isinstance(base.get("baseSprite"), dict):
                    continue
                oid = f"F14Organ{sid}{cat}"
                data = CommentedMap([("sprite", base["baseSprite"].get("sprite"))])
                state = base["baseSprite"].get("state")
                if cat in DEFAULT_STATES and state and state != DEFAULT_STATES[cat]:
                    data["state"] = state
                if cat == "Torso" and state == "blank" and "body" in rsi_states(str(data["sprite"])):
                    # the fork drew such a species (Zetan) as one unmapped `body` layer over blank parts; nubody
                    # has no such layer, so the torso carries the whole body
                    state = "body"
                sexed = SEXED_STATES.get(cat)
                overrides = None
                if sexed and state and not set(sexed) <= rsi_states(str(data["sprite"])):
                    # #Cythisiax Fixed - Wizden's head/torso pick head_m/head_f by sex; a species RSI without
                    # those (Zetan: blank/body/full) shows its own state for both sexes
                    data["state"] = state
                    overrides = CommentedMap()
                    overrides.fa.set_flow_style()
                # #Cythisiax Fixed - the dropped organ keeps Wizden's human item sprite unless the species RSI
                # has the state it would show (Zetan limbs are `blank`, and their RSI has no `l_arm`)
                item_state = str(data.get("state") or DEFAULT_STATES.get(cat, ""))
                comps = CommentedSeq([CommentedMap([("type", "VisualOrgan"), ("data", data)])])
                if overrides is not None:
                    comps[0]["sexStateOverrides"] = overrides
                if item_state and item_state in rsi_states(str(data["sprite"])):
                    spr = CommentedMap([("type", "Sprite"), ("sprite", data["sprite"])])
                    if data.get("state"):
                        spr["state"] = data["state"]
                    comps.insert(0, spr)
                generated[oid] = CommentedMap([
                    ("type", "entity"), ("parent", f"OrganHuman{cat}"), ("id", oid),
                    ("components", comps),
                ])
                organs[cat] = oid
                stats["species organ generated from its base sprite"] += 1
        aid = f"F14Appearance{sid}"
        generated[aid] = CommentedMap([
            ("type", "entity"), ("parent", "BaseSpeciesAppearance"), ("id", aid),
            ("categories", CommentedSeq(["HideSpawnMenu"])), ("name", f"{sid} appearance"),
            ("components", CommentedSeq([
                CommentedMap([("type", "InitialBody"), ("organs", organs)]),
                CommentedMap([("type", "HumanoidProfile"), ("species", sid)]),
            ])),
        ])
        generated[aid]["categories"].fa.set_flow_style()
        mob_appearance[mid] = aid
        new_parents = [aid] + [MOB_BASES.get(p, p) for p in parents_of(mob)]
        set_parents(mob, list(dict.fromkeys(new_parents)))
        mob["components"].remove(hum)
        sprite = comp(mob, "Sprite")
        if sprite is not None and "layers" in sprite:
            del sprite["layers"]
            notes["Mobs"].append(f"{where}: dropped its EE sprite layer list (Wizden species layers apply)")
        stats["mob: humanoid on EE human body -> generated appearance"] += 1
        docs.touch(mob)

    # mobs that only inherited an EE species base
    for mid, (path, mob) in docs.ents.items():
        ps = parents_of(mob)
        if any(p in MOB_BASES for p in ps):
            set_parents(mob, list(dict.fromkeys(MOB_BASES.get(p, p) for p in ps)))
            stats["mob: EE species base -> Wizden"] += 1
            docs.touch(mob)

    # whatever still carries EE HumanoidAppearance (robots, deathclaws, dolls): Wizden keeps species on
    # HumanoidProfile; the rest (EE sex/skin/markings defaults) has no place there
    for mid, (path, item) in docs.ents.items():
        hum = comp(item, "HumanoidAppearance")
        if hum is None:
            continue
        where = f"`{path.relative_to(REPO).as_posix()}` {mid}"
        prof = CommentedMap([("type", "HumanoidProfile")])
        for key in ("species", "sex", "gender", "age"):
            if key in hum:
                prof[key] = hum[key]
        dropped = [k for k in hum if k not in ("type", "species", "sex", "gender", "age")]
        if dropped:
            notes["HumanoidAppearance"].append(f"{where}: dropped {', '.join(f'`{k}`' for k in dropped)}")
        idx = item["components"].index(hum)
        item["components"][idx] = prof
        stats["HumanoidAppearance -> HumanoidProfile"] += 1
        docs.touch(item)

    def appearance_for(pid):
        for item in docs.chain(pid):
            aid = mob_appearance.get(str(item.get("id")))
            if aid:
                return aid
        return None

    dolls_used: set[str] = set()
    for path, sp in docs.species:
        where = f"`{path.relative_to(REPO).as_posix()}` species {sp.get('id')}"
        aid = appearance_for(sp.get("prototype"))
        if aid and sp.get("dollPrototype") != aid:
            dolls_used.add(str(sp.get("dollPrototype")))
            sp["dollPrototype"] = aid
            stats["species: dollPrototype -> generated appearance"] += 1
            docs.touch(sp)
        elif not aid and sp.get("prototype"):
            notes["Species"].append(f"{where}: mob `{sp.get('prototype')}` has no converted body; doll left as is")
        for key in [k for k in sp if k in SPECIES_DROP]:
            notes["Species"].append(f"{where}: dropped `{key}` (no Wizden field)")
            del sp[key]
            stats[f"species: dropped {key}"] += 1
            docs.touch(sp)

    # species name lists: EE took a plain `dataset`, Wizden takes a `localizedDataset` (values in .ftl)
    plain: dict[str, list] = {}
    localized: set[str] = set()
    all_species = [sp for _, sp in docs.species]
    for root in (PENDING, LIVE, WIZDEN):
        for path in ready.walk_files(root, ".yml"):
            text = ready.read_text(path)
            if root == LIVE and "type: species" in text:
                all_species += [x for x in convert.make_yaml(False).load(text) or []
                                if isinstance(x, dict) and x.get("type") == "species"]
            if "type: dataset" not in text and "type: localizedDataset" not in text:
                continue
            for item in convert.make_yaml(False).load(text) or []:
                if isinstance(item, dict) and item.get("type") == "dataset":
                    plain.setdefault(str(item["id"]), list(item.get("values") or []))
                elif isinstance(item, dict) and item.get("type") == "localizedDataset":
                    localized.add(str(item["id"]))
    for sp in all_species:
        for key in ("maleFirstNames", "femaleFirstNames", "lastNames"):
            did = str(sp.get(key, ""))
            if not did or did in localized or did in names_generated:
                continue
            if did not in plain:
                notes["Names"].append(f"species {sp.get('id')}: `{key}: {did}` names no dataset")
                continue
            prefix = "f14-names-" + re.sub(r"(?<!^)(?=[A-Z])", "-", did).replace("_", "-").lower() + "-"
            names_generated[did] = (prefix, plain[did])
            stats["species names: dataset -> generated localizedDataset"] += 1

    # dolls nothing else names
    for did in sorted(dolls_used):
        item = docs.ent(did)
        if item is None or not set(parents_of(item)) & (DOLL_BASES | {"AppearanceHuman", "BaseSpeciesAppearance"}):
            continue
        if docs.text_refs[did] > 2:  # its own id plus the species that named it
            notes["Dolls"].append(f"`{did}` still named elsewhere; kept")
            continue
        for path, (_, doc) in docs.files.items():
            if any(x is item for x in doc):
                doc.remove(item)
                docs.dirty.add(path)
        stats["doll entity deleted"] += 1

    # EE-only kinds read above: nubody has no use for them once converted
    for path, (_, doc) in docs.files.items():
        gone = [x for x in doc if isinstance(x, dict) and x.get("type") in CONSUMED_KINDS]
        for x in gone:
            if x.get("type") == "markingPoints":
                notes["Markings"].append(f"`{path.relative_to(REPO).as_posix()}` {x.get('id')}: EE marking limits "
                                         "dropped; species parts use Wizden's Human markings group")
            doc.remove(x)
            stats[f"removed EE {x.get('type')}"] += 1
        if gone:
            docs.dirty.add(path)

    if args.dry_run:
        print(f"dry run: {len(docs.dirty)} files would change, {len(generated)} appearances")
    else:
        for path in sorted(docs.dirty):
            text, doc = docs.files[path]
            if not doc:
                path.unlink()
                stats["file left empty: deleted"] += 1
                continue
            out = convert.keep_original_lines(
                convert.reattach_tag_comments(convert.dump(doc, convert.indented_lists(text)), text), text)
            raw = path.read_bytes()
            newline = "\r\n" if b"\r\n" in raw[:4096] else "\n"
            path.write_text(out, encoding="utf-8", newline=newline)
        if generated:
            out_path.parent.mkdir(parents=True, exist_ok=True)
            seq = CommentedSeq(generated[k] for k in sorted(generated))
            head = ("# #Cythisiax Added - generated by Tools/f14port/nubody.py: one appearance per fork EE body\n"
                    "# (InitialBody organs + HumanoidProfile species). Re-runs merge by id.\n\n")
            # one blank line between prototypes: merged items bring their old blank lines along
            body = re.sub(r"\n(?:[ \t]*\n)*(?=- type:)", "\n\n", convert.dump(seq, True))
            out_path.write_text(head + body, encoding="utf-8", newline="\n")  # #Cythisiax Fixed - LF like the other port scripts (CI re-run check)
    if names_generated and not args.dry_run:
        write_names(names_generated)
    write_log(len(docs.dirty), len(generated), args.dry_run)
    print(f"{len(docs.dirty)} files changed, {len(generated)} appearances")
    for k, v in stats.most_common():
        print(f"  {v:5d}  {k}")
    return 0


NAMES_REL = "_ft14/Datasets/names_localized.yml"
NAMES_FTL = REPO / "Content.FT14" / "Resources" / "Locale" / "en-US" / "_ft14" / "names_localized.ftl"


def write_names(names: dict[str, tuple[str, list]]):
    """Merge generated localizedDatasets (live copy once promoted) and their .ftl strings."""
    path = LIVE / NAMES_REL if (LIVE / NAMES_REL).exists() else PENDING / NAMES_REL
    have = {}
    if path.exists():
        for item in convert.make_yaml(False).load(ready.read_text(path)) or []:
            have[str(item["id"])] = item
    for did, (prefix, values) in names.items():
        have[did] = CommentedMap([("type", "localizedDataset"), ("id", did), ("values", CommentedMap([
            ("prefix", prefix), ("count", len(values))]))])
    path.parent.mkdir(parents=True, exist_ok=True)
    head = ("# #Cythisiax Added - generated by Tools/f14port/nubody.py: fork name datasets as Wizden\n"
            "# localizedDatasets for species name fields; strings in Locale/en-US/_ft14/names_localized.ftl\n\n")
    seq = CommentedSeq(have[k] for k in sorted(have))
    path.write_text(head + re.sub(r"\n(?:[ \t]*\n)*(?=- type:)", "\n\n", convert.dump(seq, False)), encoding="utf-8", newline="\n")
    lines = {}
    if NAMES_FTL.exists():
        for line in NAMES_FTL.read_text(encoding="utf-8").splitlines():
            if " = " in line and not line.startswith("#"):
                k, v = line.split(" = ", 1)
                lines[k] = v
    for prefix, values in names.values():
        for i, value in enumerate(values, 1):
            lines[f"{prefix}{i}"] = str(value)
    NAMES_FTL.parent.mkdir(parents=True, exist_ok=True)
    NAMES_FTL.write_text("# #Cythisiax Added - generated by Tools/f14port/nubody.py (fork species name lists)\n"
                         + "".join(f"{k} = {v}\n" for k, v in sorted(lines.items())), encoding="utf-8", newline="\n")


def write_log(changed: int, generated: int, dry: bool):
    out = ["# Nubody conversion log", "",
           f"Written by `Tools/f14port/nubody.py`{' (dry run)' if dry else ''}. {changed} files rewritten, "
           f"{generated} appearance entities in `F14Pending/Resources/Prototypes/{OUT_REL}`.", "",
           "## Rules applied", "", "| Count | Rule |", "|---:|---|"]
    out += [f"| {v} | {k} |" for k, v in stats.most_common()]
    for rule, lines in sorted(notes.items()):
        out += ["", f"## {rule} ({len(lines)})", ""] + [f"- {x}" for x in lines]
    LOG.write_text("\n".join(out) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    sys.exit(main())
