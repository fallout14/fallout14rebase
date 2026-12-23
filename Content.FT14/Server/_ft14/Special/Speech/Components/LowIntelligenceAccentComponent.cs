namespace Content.Server._ft14.Special.Speech.Components;

[RegisterComponent]
public sealed partial class LowIntelligenceAccentComponent : Component
{
    // #Cythisiax Added - the last line this character said, mangled and as they meant it, so others as dim as them can follow it
    [ViewVariables]
    public string? Spoken;

    [ViewVariables]
    public string? Meant;
}
