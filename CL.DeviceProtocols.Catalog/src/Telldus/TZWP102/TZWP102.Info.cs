namespace CL.DeviceProtocols.Catalog.Telldus;

/// <summary>What the Telldus TZWP-102 plug-in switch is.</summary>
public class TZWP102Info : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public TZWP102Info()
    {
        Id = "telldus/tzwp-102";
        Vendor = Vendors.Telldus;
        Name = "TZWP-102 plug-in switch";
        Description = "Plug-in on/off switch with power and energy metering";
        Icon = "plug";
        Category = DeviceCategory.Energy;
        Power = PowerSource.Mains;
        Source = Sources.ZWaveJs("0x0176/tzwp-102.json");
        Creator = "CodeLogic";
        Status = DeviceClassStatus.Written;
    }
}
