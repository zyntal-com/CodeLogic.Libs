namespace CL.DeviceProtocols.Catalog.Danfoss;

/// <summary>What the Danfoss LC-13 Living Connect is.</summary>
public class LC13Info : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public LC13Info()
    {
        Id = "danfoss/lc-13";
        Vendor = Vendors.Danfoss;
        Name = "LC-13 Living Connect";
        Description = "Battery radiator thermostat";
        Icon = "radiator";
        Category = DeviceCategory.Climate;
        Power = PowerSource.Battery;
        Notes =
        [
            "It sleeps: a new temperature gets there when it wakes up.",
        ];
        Source = Sources.ZWaveJs("0x0002/lc-13.json");
        Creator = "CodeLogic";
        Status = DeviceClassStatus.Written;
    }
}
