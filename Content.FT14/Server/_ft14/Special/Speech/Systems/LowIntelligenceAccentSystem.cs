using Content.Server._ft14.Chat.Systems; // #Cythisiax Added
using Content.Shared.Chat; // #Cythisiax Added
using Content.Shared.Speech.EntitySystems; // #Cythisiax Edited - for AccentSystem
using System.Text.RegularExpressions;
using Content.Server.Speech;
using Content.Server._ft14.Special.Speech.Components;
using Robust.Shared.Random;

namespace Content.Server._ft14.Special.Speech.EntitySystems
{
    public sealed partial class LowIntelligenceAccentSystem : EntitySystem
    {

        private static readonly Regex yesRegex = new(@"(?:yes\b|yep\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex noRegex = new(@"(?:no\b|nope\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ingRegex = new(@"(?:ing\b|in\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ilityRegex = new(@"(?:ility\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex tionRegex = new(@"(?:tion\b|tions\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex lettersRegex = new(@"[ao]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public override void Initialize()
        {
            // #Cythisiax Edited - goes last, after every other accent, so what the character meant can be kept next to
            // what came out. Other low Intelligence characters get the meant line, suggestion 164
            SubscribeLocalEvent<TransformSpeechEvent>(OnTransformSpeech,
                before: [typeof(MegaphoneSystem)], after: [typeof(AccentSystem)]);
        }

        public string Accentuate(string message)
        {
            message = message.Trim();

            message = yesRegex.Replace(message, "duh");
            message = noRegex.Replace(message, "nungh");
            message = ingRegex.Replace(message, "uuuh");
            message = ilityRegex.Replace(message, "uuity");
            message = tionRegex.Replace(message, "tuun");

            message = lettersRegex.Replace(message, "u");

            return message;
        }

        private void OnTransformSpeech(TransformSpeechEvent args)
        {
            if (args.Cancelled || !TryComp<LowIntelligenceAccentComponent>(args.Sender, out var accent))
                return;

            accent.Meant = args.Message;
            args.Message = Accentuate(args.Message);
            accent.Spoken = args.Message;
        }
    }
}
