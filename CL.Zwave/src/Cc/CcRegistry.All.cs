namespace CL.Zwave.Cc;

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
    ];

    private static IEnumerable<CcDefinition> CoreDefinitions() =>
    [
        Application.BinarySwitchCc.Definition,
    ];
}
