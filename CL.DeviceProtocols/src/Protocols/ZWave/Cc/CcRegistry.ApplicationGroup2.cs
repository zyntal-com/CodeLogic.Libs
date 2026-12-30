namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

public static partial class CcRegistry
{
    private static IEnumerable<CcDefinition> ApplicationGroup2() =>
    [
        Application.NotificationCc.Definition,
        Application.ConfigurationCc.Definition,
        Application.ProtectionCc.Definition,
        Application.ClockCc.Definition,
        Application.TimeCc.Definition,
        Application.TimeParametersCc.Definition,
        Application.NodeNamingAndLocationCc.Definition,
        Application.LanguageCc.Definition,
        Application.AlarmSensorCc.Definition,
        Application.LockCc.Definition,
        Application.PowerlevelCc.Definition,
        Application.SoundSwitchCc.Definition,
        Application.ColorSwitchCc.Definition,
    ];
}
