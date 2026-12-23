// #Cythisiax Added - say and whisper language copies, moved out of Wizden's ChatSystem.PrivateAPI.cs unchanged
using Content.Shared._ft14.Language;
using Content.Shared.Chat;
using Content.Shared.Speech;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server.Chat.Systems;

public sealed partial class ChatSystem
{
    // #Cythisiax Added - the say wrap, taken out of SendEntitySpeak
    private (string Wrapped, Func<string, string, string> Wrap) BuildSayWrap(
        EntityUid source,
        SpeechVerbPrototype speech,
        string messageName,
        string message,
        LanguagePrototype language)
    {
        // #Cythisiax Added - fork speech font/size overrides (Content.FT14 SpeechFontOverrideSystem)
        var fontEv = new Content.Shared._ft14.Common.Speech.SpeechFontOverrideEvent(source, speech.FontId);
        RaiseLocalEvent(source, ref fontEv);
        var fontSizeEv = new Content.Shared._ft14.Common.Speech.SpeechFontSizeOverrideEvent(speech.FontSize);
        RaiseLocalEvent(source, ref fontSizeEv);

        // #Cythisiax Edited - the language picks verb, font and colour, and each listener gets their own copy
        var verb = Loc.GetString(_language.PickVerb(language, _random) ?? _random.Pick(speech.SpeechVerbStrings));
        var sayWrap = _language.WrapOverride(language, "Speak") ?? (speech.Bold ? "chat-manager-entity-say-bold-wrap-message" : "chat-manager-entity-say-wrap-message");
        string Wrap(string _, string content) => Loc.GetString(sayWrap,
            ("entityName", messageName),
            ("verb", verb),
            ("fontType", language.Speech.FontId ?? fontEv.Font), // #Cythisiax Edited - was speech.FontId
            ("fontSize", language.Speech.FontSize ?? (fontSizeEv.IsActive ? fontSizeEv.FontSize : speech.FontSize)), // #Cythisiax Edited - was speech.FontSize
            ("color", (language.Speech.Color ?? Color.White).ToHex()),
            ("message", content));
        var wrappedMessage = Wrap(message, _language.Markup(message, language, null));

        return (wrappedMessage, Wrap);
    }

    // #Cythisiax Added - one listener's whisper, taken out of the SendEntityWhisper recipient loop
    private void SendWhisperCopy(
        ICommonSession session,
        ICChatRecipientData data,
        EntityUid listener,
        EntityUid source,
        string message,
        string obfuscatedMessage,
        string name,
        string nameIdentity,
        LanguagePrototype language,
        string whisperWrap,
        string fontType,
        string color)
    {
        // #Cythisiax Added - the listener's own copy: language first, then whisper distance
        var heard = _language.Translate(_language.HeardFrom(source, listener, message), language, listener); // #Cythisiax Edited - low Intelligence speech
        var heardFaint = heard == message ? obfuscatedMessage : ObfuscateMessageReadability(heard, 0.2f);

        if (data.Range <= WhisperClearRange) // #Cythisiax Edited - observers handled above
            _chatManager.ChatMessageToOne(ChatChannel.Whisper, heard, Loc.GetString(whisperWrap,
                ("entityName", name), ("fontType", fontType), ("fontSize", 11), ("color", color),
                ("message", _language.Markup(heard, language, listener))), source, false, session.Channel);
        //If listener is too far, they only hear fragments of the message
        else if (_examineSystem.InRangeUnOccluded(source, listener, WhisperMuffledRange))
            _chatManager.ChatMessageToOne(ChatChannel.Whisper, heardFaint, Loc.GetString(whisperWrap,
                ("entityName", nameIdentity), ("fontType", fontType), ("fontSize", 11), ("color", color),
                ("message", _language.Markup(heardFaint, language, listener))), source, false, session.Channel);
        //If listener is too far and has no line of sight, they can't identify the whisperer's identity
        else
            _chatManager.ChatMessageToOne(ChatChannel.Whisper, heardFaint, Loc.GetString("chat-manager-entity-whisper-unknown-wrap-message",
                ("message", _language.Markup(heardFaint, language, listener))), source, false, session.Channel);
    }
}
