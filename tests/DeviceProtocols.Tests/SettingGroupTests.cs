using CL.DeviceProtocols;
using CL.DeviceProtocols.Catalog.Aeotec;

namespace DeviceProtocols.Tests;

public class SettingGroupTests
{
    [Fact]
    public void EveryCatalogSettingHasAConsistentGroup()
    {
        var labels = new Dictionary<string, string>();
        foreach (var entry in CL.DeviceProtocols.Catalog.Catalog.All)
        {
            var settings = entry.Create().Settings;
            foreach (var setting in settings.Defined)
            {
                var group = setting.Group;
                Assert.True(setting.AssignedGroup is not null, $"{entry.Id}/{setting.Name}");
                Assert.Matches("^[a-z0-9_]+(/[a-z0-9_]+)*$", group.Key);
                Assert.False(string.IsNullOrWhiteSpace(group.Label));
                if (!labels.TryAdd(group.Key, group.Label))
                    Assert.Equal(labels[group.Key], group.Label);
            }

            var groups = settings.Groups;
            Assert.Equal(settings.OrderBy(s => s.Group.Order).Select(s => s.Group.Key).Distinct(), groups.Select(g => g.Group.Key));
            foreach (var group in groups)
                Assert.Equal(settings.Where(s => s.Group == group.Group), group.Settings);
        }
    }

    [Fact]
    public void SensitivityBelongsToTheSensorOnThisProduct()
    {
        var pir = new CL.DeviceProtocols.Catalog.AOYAN.AY204Z();
        var vibration = new CL.DeviceProtocols.Catalog.Aqara.DJT11LM();
        Assert.Equal(SettingGroups.Motion, pir.Settings.Sensitivity.Group);
        Assert.Equal(SettingGroups.Vibration, vibration.Settings.Sensitivity.Group);
        Assert.Equal("Motion sensor", Assert.Single(pir.Settings.Groups).Group.Label);
        Assert.Equal("Vibration sensor", Assert.Single(vibration.Settings.Groups).Group.Label);
    }

    [Fact]
    public void LightIncludesBothLimitsAndCalibration()
    {
        var sensor = new MultiSensor6();
        Assert.Equal(SettingGroups.General, sensor.Settings.Groups[0].Group);
        Assert.Equal("aeotec_multisensor6/reset", sensor.Settings.Groups[^1].Group.Key);
        Assert.Equal("PIR motion sensor", sensor.Settings.MotionSensitivity.Group.Label);
        Assert.Equal("Temperature alerts", sensor.Settings.ReportTemperatureAboveLimit.Group.Label);
        var light = Assert.Single(sensor.Settings.Groups, g => g.Group.Key == "aeotec_multisensor6/light_alerts");
        Assert.Contains(sensor.Settings.UpperLuminanceLimit, light.Settings);
        Assert.Contains(sensor.Settings.LowerLuminanceLimit, light.Settings);
        Assert.DoesNotContain(sensor.Settings.LuminanceCalibration, light.Settings);
        Assert.DoesNotContain(sensor.Settings.HumidityCalibration, light.Settings);
    }
}
