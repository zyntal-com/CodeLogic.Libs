namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

public static partial class CcRegistry
{
    private static IEnumerable<CcDefinition> ApplicationGroup1() =>
    [
        Application.MultilevelSwitchCc.Definition,
        Application.SceneActivationCc.Definition,
        Application.SceneActuatorConfigurationCc.Definition,
        Application.SceneControllerConfigurationCc.Definition,
        Application.BinarySensorCc.Definition,
        Application.MultilevelSensorCc.Definition,
        Application.MeterCc.Definition,
        Application.CentralSceneCc.Definition,
        Application.IndicatorCc.Definition,
    ];
}
