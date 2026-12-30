namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

public static partial class CcRegistry
{
    private static IEnumerable<CcDefinition> SpecializedGroup1() =>
    [
        Specialized.BarrierOperatorCc.Definition,
        Specialized.BasicWindowCoveringCc.Definition,
        Specialized.DoorLockCc.Definition,
        Specialized.DoorLockLoggingCc.Definition,
        Specialized.EntryControlCc.Definition,
        Specialized.ScheduleEntryLockCc.Definition,
        Specialized.UserCodeCc.Definition,
        Specialized.UserCredentialCc.Definition,
        Specialized.WindowCoveringCc.Definition,
    ];
}
