namespace Content.Server._ft14.Traits;

[RegisterComponent, Access(typeof(NarcolepsyWarningSystem))]
public sealed partial class NarcolepsyWarningComponent : Component
{
    public TimeSpan WarnedFor;
}
