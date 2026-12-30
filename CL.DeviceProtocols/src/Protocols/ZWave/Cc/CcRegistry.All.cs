namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

public static partial class CcRegistry
{
    // Every implemented CC, by group. Each group lives in its own CcRegistry.<Group>.cs file.
    private static IEnumerable<CcDefinition> AllDefinitions() =>
    [
        .. CoreDefinitions(),
        .. ApplicationGroup1(),
        .. ApplicationGroup2(),
        .. SpecializedGroup1(),
        .. SpecializedGroup2(),
        .. SpecializedGroup3(),
    ];

    private static IEnumerable<CcDefinition> CoreDefinitions() =>
    [
        Application.BinarySwitchCc.Definition,
        Management.NoOperationCc.Definition,
        Management.BasicCc.Definition,
        Management.VersionCc.Definition,
        Management.ManufacturerSpecificCc.Definition,
        Management.ZWavePlusInfoCc.Definition,
        Management.ApplicationStatusCc.Definition,
        Management.DeviceResetLocallyCc.Definition,
        Management.HailCc.Definition,
        Management.InclusionControllerCc.Definition,
        Management.BatteryCc.Definition,
        Management.WakeUpCc.Definition,
        Management.AssociationCc.Definition,
        Management.MultiChannelAssociationCc.Definition,
        Management.AssociationGroupInfoCc.Definition,
        Management.FirmwareUpdateMetaDataCc.Definition,
        Encapsulation.SupervisionCc.Definition,
        Encapsulation.MultiChannelCc.Definition,
        Encapsulation.Crc16Cc.Definition,
        Encapsulation.MultiCommandCc.Definition,
        Encapsulation.TransportServiceCc.Definition,
        Encapsulation.Security2Cc.Definition,
        Encapsulation.SecurityCc.Definition,
    ];
}
