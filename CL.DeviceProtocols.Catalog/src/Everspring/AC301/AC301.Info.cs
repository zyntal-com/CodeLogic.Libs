namespace CL.DeviceProtocols.Catalog.Everspring;

/// <summary>What the Everspring AC301 radiator valve is.</summary>
public class AC301Info : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public AC301Info()
    {
        Id = "everspring/ac301";
        Vendor = Vendors.Everspring;
        Name = "AC301 radiator valve";
        Description = "Thermostatic radiator valve";
        AlsoSoldAs = ["Popp", "Stella Z"];
        Icon = "radiator";
        Category = DeviceCategory.Climate;
        Power = PowerSource.Battery;
        Notes =
        [
            "It listens every second: a new temperature gets there at once.",
        ];
        Source = Sources.ZWaveJs("0x0060/ac301.json");
        Creator = "CodeLogic";
        Status = DeviceClassStatus.Written;
    }
}
