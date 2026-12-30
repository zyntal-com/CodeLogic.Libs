namespace CL.DeviceProtocols.Catalog.Everspring;

/// <summary>What the Everspring AN179 / HAN02 in-wall switch is.</summary>
public class AN179Info : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public AN179Info()
    {
        Id = "everspring/an179";
        Vendor = Vendors.Everspring;
        Name = "AN179 / HAN02 in-wall switch";
        Description = "In-wall on/off switch module";
        Icon = "switch";
        Category = DeviceCategory.Lighting;
        Power = PowerSource.Mains;
        Source = Sources.ZWaveJs("0x0060/an179.json");
        Creator = "CodeLogic";
        Status = DeviceClassStatus.Written;
    }
}
