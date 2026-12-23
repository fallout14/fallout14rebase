// SPDX-License-Identifier: AGPL-3.0-or-later
// #Cythisiax Added - the port's language system: chat-side helpers used by
// Wizden's ChatSystem and RadioSystem (their edits are marked #Cythisiax).

using System.Linq;
using Content.Server._ft14.Special.Speech.Components; // #Cythisiax Added
using Content.Shared._ft14.Language;
using Robust.Shared.Random;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._ft14.Language;

public sealed class LanguageSystem : SharedLanguageSystem
{
    /// <summary>Starts a per-message language choice: <c>%zh hello</c>.</summary>
    public const char LanguagePrefix = '%';

    /// <summary>Language of the message each entity is sending right now, so radio relays use the same one.</summary>
    private readonly Dictionary<EntityUid, ProtoId<LanguagePrototype>> _sending = new();

    /// <summary>Messages being dispatched right now, so devices that repeat one (radio, telephone, camera) keep its language.</summary>
    private readonly List<(LanguagePrototype Language, string Message)> _relaying = new();

    public LanguagePrototype UniversalProto => Proto.Index(Universal);

    /// <summary>
    ///     The language <paramref name="source"/> says <paramref name="message"/> in. A leading
    ///     <c>%key</c> naming a language the source speaks picks it for this message and is stripped.
    /// </summary>
    public LanguagePrototype ResolveLanguage(EntityUid source, ref string message)
    {
        // A device has no languages of its own; repeating a message, it repeats it in the language it heard.
        if (_relaying.Count > 0
            && !HasComp<LanguageSpeakerComponent>(source)
            && SameWords(_relaying[^1].Message, message))
            return _relaying[^1].Language;

        if (message.Length > 1 && message[0] == LanguagePrefix
            && TryComp<LanguageSpeakerComponent>(source, out var speaker))
        {
            var space = message.IndexOf(' ');
            var key = (space < 0 ? message[1..] : message[1..space]).ToLowerInvariant();
            foreach (var id in speaker.Spoken)
            {
                if (!Proto.TryIndex(id, out var proto) || proto.PrefixKey != key && id.Id.ToLowerInvariant() != key)
                    continue;
                message = space < 0 ? string.Empty : message[(space + 1)..].TrimStart();
                return proto;
            }
        }

        return Proto.TryIndex(GetCurrentLanguage(source), out var current) ? current : UniversalProto;
    }

    /// <summary>Marks the language of the message <paramref name="source"/> is sending, until <see cref="EndMessage"/>.</summary>
    public void BeginMessage(EntityUid source, LanguagePrototype language, string message)
    {
        _sending[source] = language.ID;
        _relaying.Add((language, message));
    }

    public void EndMessage(EntityUid source)
    {
        _sending.Remove(source);
        if (_relaying.Count > 0)
            _relaying.RemoveAt(_relaying.Count - 1);
    }

    /// <summary>Equal apart from case and punctuation, which chat sanitising may change on the way through a device.</summary>
    private static bool SameWords(string a, string b)
    {
        return string.Equals(
            string.Concat(a.Where(char.IsLetterOrDigit)),
            string.Concat(b.Where(char.IsLetterOrDigit)),
            StringComparison.OrdinalIgnoreCase);
    }

    public override ProtoId<LanguagePrototype> GetSpeakingLanguage(EntityUid uid) => GetMessageLanguage(uid).ID;

    /// <summary>The language of the message <paramref name="source"/> is sending, else its current one.</summary>
    public LanguagePrototype GetMessageLanguage(EntityUid source)
    {
        var id = _sending.TryGetValue(source, out var sending) ? sending : GetCurrentLanguage(source);
        return Proto.TryIndex(id, out var proto) ? proto : UniversalProto;
    }

    /// <summary>
    ///     Chat markup for a message as heard: escaped text in the language's colour, prefixed with the language name
    ///     when the language is a visible one and the listener follows it but is not speaking it themselves. <paramref name="heard"/> is plain text,
    ///     already translated for the listener. On the <paramref name="radio"/> the common tongue keeps the channel's colour.
    /// </summary>
    public string Markup(string heard, LanguagePrototype language, EntityUid? listener, bool radio = false)
    {
        var text = FormattedMessage.EscapeText(heard);
        if (language.Speech.Color is { } color && (!radio || language.IsVisibleLanguage))
            text = $"[color={color.ToHex()}]{text}[/color]";

        if (listener is { } who
            && language.ID != Universal
            && language.IsVisibleLanguage // The common tongue gets no tag, as in the fork.
            && TryComp<LanguageSpeakerComponent>(who, out var speaker)
            && speaker.CurrentLanguage != language.ID
            && Comprehension(who, language) > 0f)
        {
            var tagColor = (language.Speech.Color ?? Color.Gray).ToHex();
            text = $"[color={tagColor}]\\[{FormattedMessage.EscapeText(language.Name)}\\][/color] {text}";
        }

        return text;
    }

    /// <summary>
    ///     #Cythisiax Added - a low Intelligence speaker's line as they meant it, when the listener is low Intelligence
    ///     too. Everyone else gets the mangled line. A wielded megaphone shouts the line after it was mangled.
    /// </summary>
    public string HeardFrom(EntityUid? source, EntityUid listener, string message)
    {
        if (!TryComp<LowIntelligenceAccentComponent>(source, out var accent)
            || accent.Spoken is not { } spoken
            || accent.Meant is not { } meant
            || !HasComp<LowIntelligenceAccentComponent>(listener))
            return message;

        if (message == spoken)
            return meant;

        return message == spoken.ToUpperInvariant() ? meant.ToUpperInvariant() : message;
    }

    /// <summary>
    ///     Builds each listener's copy of a message through <paramref name="wrap"/> (plain heard text, markup),
    ///     caching by what they hear so a crowd costs a handful of translations.
    /// </summary>
    public Func<EntityUid?, (string Heard, string Wrapped)> PerListener(
        string message,
        LanguagePrototype language,
        Func<string, string, string> wrap,
        bool radio = false,
        EntityUid? source = null) // #Cythisiax Added - who said it, for low Intelligence speech
    {
        var cache = new Dictionary<(string, bool), (string, string)>();
        return listener =>
        {
            var heard = listener is { } who ? Translate(HeardFrom(source, who, message), language, who) : message; // #Cythisiax Edited
            var tagged = listener is { } l && TryComp<LanguageSpeakerComponent>(l, out var s) && s.CurrentLanguage != language.ID;
            if (cache.TryGetValue((heard, tagged), out var hit))
                return hit;
            var built = (heard, wrap(heard, Markup(heard, language, listener, radio)));
            cache[(heard, tagged)] = built;
            return built;
        };
    }

    /// <summary>The language's own chat layout for <paramref name="chatType"/> ("Speak", "Whisper"), if it has one.</summary>
    public string? WrapOverride(LanguagePrototype language, string chatType)
    {
        return language.Speech.MessageWrapOverrides.TryGetValue(chatType, out var wrap) ? wrap.Id : null;
    }

    /// <summary>A verb from the language's overrides ("barks"), if it has any.</summary>
    public LocId? PickVerb(LanguagePrototype language, Robust.Shared.Random.IRobustRandom random)
    {
        if (language.Speech.SpeechVerbOverrides is { Count: > 0 } verbs)
            return random.Pick(verbs);
        return null;
    }
}
