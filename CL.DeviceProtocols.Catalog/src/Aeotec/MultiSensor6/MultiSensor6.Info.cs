namespace CL.DeviceProtocols.Catalog.Aeotec;

/// <summary>What the Aeotec MultiSensor 6 (ZW100) is.</summary>
public class MultiSensor6Info : DeviceInfo
{
    /// <summary>Fills it in.</summary>
    public MultiSensor6Info()
    {
        Id = "aeotec/zw100";
        Vendor = Vendors.Aeotec;
        Name = "MultiSensor 6 (ZW100)";
        Description = "Motion, temperature, humidity, light, UV and vibration sensor";
        Icon = "sensor";
        Category = DeviceCategory.Sensors;
        Power = PowerSource.Either;
        Notes =
        [
            "Its settings are sent at its next wake-up when it runs on batteries: press the button on the back to wake it.",
        ];
        Source = Sources.ZWaveJs("0x0086/zw100.json");
        Creator = "CodeLogic";
        Status = DeviceClassStatus.Written;
    }
}
