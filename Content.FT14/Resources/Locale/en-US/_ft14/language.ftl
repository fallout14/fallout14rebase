# #Cythisiax Added - the port's language system.

## Names of the EE languages the fork uses (copied from fallout14 Resources/Locale/en-US/language/languages.ftl).

language-Cat-name = Cat
language-Cat-description = Meow

language-Dog-name = Dog
language-Dog-description = Bark!

language-Monkey-name = Monkey
language-Monkey-description = Oooook!

language-Mouse-name = Mouse
language-Mouse-description = Squeeek!

language-Chicken-name = Chicken
language-Chicken-description = Coot!

language-Cow-name = Cow
language-Cow-description = Moooo!

language-Crab-name = Crab
language-Crab-description = Click!

language-Kobold-name = Kobold
language-Kobold-description = Hiss!

language-Hissing-name = Hissing
language-Hissing-description = Hiss!

language-Eldritch-name = Eldritch
language-Eldritch-description =
    A language that is considered to be long forgotten - now the only speakers of this profaned tongue of screeches and
    mumbles are the followers of an ancient God of Blood.

language-Universal-name = Universal
language-Universal-description = What are you?

language-RobotTalk-name = RobotTalk
language-RobotTalk-description = A language consisting of harsh binary chirps, whistles, hisses, and whines. Organic tongues cannot speak it without aid from special translators.

language-Sign-name = Basic Sign Language
language-Sign-description = BSL - This sign language is prevalent among mute and deaf people.

language-Nekomimetic-name = Nekomimetic
language-Nekomimetic-description = To the casual observer, this language is an incomprehensible mess of broken Japanese. To the Felinids and Oni, it's somehow comprehensible.

language-Calcic-name = Calcic
language-Calcic-description = The bone-rattling language of skeletons and Plasmamen. It sounds like a harmonic trousle of bones with a humerus tone, sans any off-tune ribbing.

language-TauCetiBasic-name = Tau-Ceti Basic
language-TauCetiBasic-description =
    A spiritual successor of Esperanto, established in 2404 in Tau Ceti by Ceti intellectuals.
    Its unique, fully customized alphabet and structure allow it to be spoken even by most alien species.
    It's the official language of Tau Ceti and has growing traction in diplomatic circles and Universalists across human space.

language-Latin-name = Latin
language-Latin-description =
    An ancient language of old Earth kept alive by scholars, traditionalists, and the Legion.
    Its clipped, formal phrasing carries an archaic weight even when casually spoken.

## Keys for speaking one message in a language: %key message

language-English-prefix = en
language-Chinese-prefix = zh
language-Spanish-prefix = es
language-Tribal-prefix = tr
language-N14BrotherBeep-prefix = bos
language-N14Robot-prefix = bin
language-N14Dog-prefix = dog
language-N14Insect-prefix = bug
language-MisfitsHorse-prefix = horse
language-Latin-prefix = la
language-Sign-prefix = sign
language-TauCetiBasic-prefix = tcb
language-RobotTalk-prefix = robo
language-Nekomimetic-prefix = neko
language-Crab-prefix = crab
language-Cow-prefix = cow
language-Chicken-prefix = chick
language-Cat-prefix = cat
language-Dog-prefix = woof
language-Monkey-prefix = monkey
language-Mouse-prefix = mouse
language-Kobold-prefix = kobold
language-Hissing-prefix = hiss
language-Eldritch-prefix = eld
language-Calcic-prefix = calc

## Language menu

language-menu-title = Languages
language-menu-hint = Click a language to speak in it. To use another for one message, start it with [color=yellow]%key[/color], e.g. [color=yellow]%en hello[/color].
language-menu-entry = {$name}  (%{$key})
language-menu-entry-understood = {$name}  (understood only)

## Commands

cmd-languagelist-desc = Lists the languages you speak and understand.
cmd-languagelist-help = Usage: languagelist
cmd-languagelist-universal = You have no language barrier: you speak and understand everyone.
cmd-languagelist-entry = {$name} (%{$key}){$suffix}
cmd-languagelist-understood-only = {" "}- understood only
cmd-languagelist-speaking = {" "}- speaking
cmd-languageselect-desc = Speak in one of your languages.
cmd-languageselect-help = Usage: languageselect <language id, key or name>
cmd-languageselect-unknown = You do not speak a language called '{$language}'.
cmd-languageselect-hint = <language>
cmd-languageadd-desc = Teaches an entity a language.
cmd-languageadd-help = Usage: languageadd <entity> <language> [speak=true] [understand=true]
cmd-languageadd-speak-hint = [speak]
cmd-languageadd-understand-hint = [understand]
cmd-languageremove-desc = Makes an entity forget a language.
cmd-languageremove-help = Usage: languageremove <entity> <language> [speak=true] [understand=true]

## Sign language chat layout (copied from fallout14 Resources/Locale/en-US/language/languages-sign.ftl)

chat-sign-language-message-wrap = [italic][BubbleHeader][Name]{$entityName}[/Name][/BubbleHeader][/italic] [BubbleContent][italic]{$verb} [font="{$fontType}" size={$fontSize}][color={$color}]{$message}[/color][/font][/italic][/BubbleContent]
chat-sign-language-whisper-wrap = [italic][BubbleHeader][Name]{$entityName}[/Name][/BubbleHeader][/italic] [BubbleContent][italic]subtly gestures [font="{$fontType}" size={$fontSize}][color={$color}]{$message}[/color][/font][/italic][/BubbleContent]

chat-speech-verb-sign-1 = gestures
chat-speech-verb-sign-2 = signs
chat-speech-verb-sign-3 = waves
