namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

public static partial class CcRegistry
{
    // Command classes that zwave-js does not have; built from the Z-Wave specification.
    private static IEnumerable<CcDefinition> SpecializedGroup3() =>
    [
        Specialized.AllSwitchCc.Definition,
        Specialized.PulseMeterCc.Definition,
        Specialized.HrvStatusCc.Definition,
        Specialized.HrvControlCc.Definition,
        Specialized.MoveToPositionWindowCoveringCc.Definition,
        Specialized.ScheduleCc.Definition,
        Specialized.SimpleAVControlCc.Definition,
        Specialized.SensorConfigurationCc.Definition,
    ];
}
