namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

public static partial class CcRegistry
{
    private static IEnumerable<CcDefinition> SpecializedGroup2() =>
    [
        Specialized.ThermostatModeCc.Definition,
        Specialized.ThermostatSetpointCc.Definition,
        Specialized.ThermostatOperatingStateCc.Definition,
        Specialized.ThermostatFanModeCc.Definition,
        Specialized.ThermostatFanStateCc.Definition,
        Specialized.ThermostatSetbackCc.Definition,
        Specialized.ClimateControlScheduleCc.Definition,
        Specialized.HumidityControlModeCc.Definition,
        Specialized.HumidityControlSetpointCc.Definition,
        Specialized.HumidityControlOperatingStateCc.Definition,
        Specialized.IrrigationCc.Definition,
        Specialized.EnergyProductionCc.Definition,
        Specialized.ManufacturerProprietaryCc.Definition,
        Specialized.ZWaveProtocolCc.Definition,
        Specialized.ZWaveLongRangeCc.Definition,
    ];
}
