using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nvm;

namespace DeviceProtocols.Tests;

/// <summary>Changes to single values and files with <see cref="NvmEditor"/>.</summary>
public class NvmEditorTests
{
    private static NvmEditor Open700(string sdk = "7.21.0", bool shared = false) => NvmEditor.Open(NvmConverter.Write700(
        NvmConverterTests.Sample700() with { Meta = new Nvm3Meta { SharedFileSystem = shared } }, sdk).ValueOrThrow()).ValueOrThrow();

    private static NvmEditor Open500(string protocol = "6.07") =>
        NvmEditor.Open(NvmConverter.Write500(NvmConverterTests.Sample500(), protocol).ValueOrThrow()).ValueOrThrow();

    private static NvmEditor Reopen(NvmEditor editor)
    {
        editor.Commit().ThrowIfFailure();
        Assert.False(editor.HasPendingChanges);
        return NvmEditor.Open(editor.ToArray()).ValueOrThrow();
    }

    public static TheoryData<string> Images => ["7.0.0", "7.12.0", "7.21.0", "800", "6.07"];

    private static NvmEditor Open(string image) => image switch
    {
        "800" => Open700(shared: true),
        "6.07" => Open500(),
        _ => Open700(image),
    };

    [Theory]
    [MemberData(nameof(Images))]
    public void Values_both_series_have_can_be_changed(string image)
    {
        var editor = Open(image);
        Assert.Equal(image switch { "800" => NvmSeries.Series800, "6.07" => NvmSeries.Series500, _ => NvmSeries.Series700 }, editor.Series);

        Change(NvmProperties.HomeId, 0x01020304u);
        Change(NvmProperties.NodeId, (ushort)5);
        Change(NvmProperties.LastNodeId, (byte)6);
        Change(NvmProperties.StaticControllerNodeId, (ushort)7);
        Change(NvmProperties.SucLastIndex, (byte)8);
        Change(NvmProperties.ControllerConfiguration, (byte)9);
        Change(NvmProperties.MaxNodeId, (byte)10);
        Change(NvmProperties.ReservedId, (byte)11);
        Change(NvmProperties.SystemState, (byte)12);
        ChangeList(NvmProperties.PreferredRepeaters, [1, 232]);
        ChangeList(NvmProperties.AppRouteLock, [2, 7]);
        ChangeList(NvmProperties.RouteSlaveSuc, [3]);
        ChangeList(NvmProperties.SucPendingUpdate, []);
        ChangeList(NvmProperties.PendingDiscovery, [4, 5]);

        var info = editor.Get(NvmProperties.NodeInfo(2)).ValueOrThrow() with { GenericDeviceClass = 0x21, Neighbors = [9] };
        editor.Set(NvmProperties.NodeInfo(2), info).ThrowIfFailure();
        editor.Set(NvmProperties.NodeInfo(232), info).ThrowIfFailure();
        editor.Delete(NvmProperties.NodeInfo(7)).ThrowIfFailure();
        editor.Set(NvmProperties.NodeRoutes(7), new NvmRoutes(new NvmRoute { DataRate = NvmRouteDataRate.Rate9k6, Repeaters = [2] }, null)).ThrowIfFailure();
        editor.Delete(NvmProperties.NodeRoutes(2)).ThrowIfFailure();
        var entries = Enumerable.Range(1, 20).Select(i => new NvmSucUpdateEntry { NodeId = (byte)i, ChangeType = 1 }).ToArray();
        editor.Set(NvmProperties.SucUpdateEntries, entries).ThrowIfFailure();

        editor = Reopen(editor);
        Assert.Equal(0x01020304u, editor.Get(NvmProperties.HomeId).ValueOrThrow());
        Assert.Equal(12, editor.Get(NvmProperties.SystemState).ValueOrThrow());
        Assert.Equal([1, 232], editor.Get(NvmProperties.PreferredRepeaters).ValueOrThrow());
        foreach (var id in (int[])[2, 232])
        {
            var changed = editor.Get(NvmProperties.NodeInfo(id)).ValueOrThrow();
            Assert.Equal(0x21, changed.GenericDeviceClass);
            Assert.Equal([9], changed.Neighbors);
        }
        Assert.Equal(ZWaveErrors.NvmObjectNotFound, editor.Get(NvmProperties.NodeInfo(7)).Error!.Code);
        Assert.Equal([2], editor.Get(NvmProperties.NodeRoutes(7)).ValueOrThrow().LastWorking!.Repeaters!);
        if (image == "6.07") Assert.Null(editor.Get(NvmProperties.NodeRoutes(2)).ValueOrThrow().LastWorking);
        else Assert.Equal(ZWaveErrors.NvmObjectNotFound, editor.Get(NvmProperties.NodeRoutes(2)).Error!.Code);
        Assert.Equal(entries.Select(e => e.NodeId), editor.Get(NvmProperties.SucUpdateEntries).ValueOrThrow().Select(e => e.NodeId));

        // Fewer entries than before: the files that are not needed any more must go.
        editor.Set(NvmProperties.SucUpdateEntries, entries[..3]).ThrowIfFailure();
        Assert.Equal(3, Reopen(editor).Get(NvmProperties.SucUpdateEntries).ValueOrThrow().Count);
        editor.Delete(NvmProperties.SucUpdateEntries).ThrowIfFailure();

        void Change<T>(NvmProperty<T> property, T value) where T : notnull
        {
            editor.Set(property, value).ThrowIfFailure();
            Assert.Equal(value, editor.Get(property).ValueOrThrow()); // also before Commit
        }

        void ChangeList(NvmProperty<IReadOnlyList<int>> property, int[] value)
        {
            editor.Set(property, value).ThrowIfFailure();
            Assert.Equal(value, editor.Get(property).ValueOrThrow());
        }
    }

    [Fact]
    public void Values_of_the_700_series_can_be_changed()
    {
        var editor = Open700(shared: true);
        editor.Set(NvmProperties.ApplicationName, "Stick").ThrowIfFailure();
        editor.Set(NvmProperties.ApplicationVersion, "7.22.1").ThrowIfFailure();
        editor.Set(NvmProperties.ApplicationFileFormat, 1).ThrowIfFailure();
        editor.Set(NvmProperties.IsListening, false).ThrowIfFailure();
        editor.Set(NvmProperties.GenericDeviceClass, (byte)1).ThrowIfFailure();
        editor.Set(NvmProperties.LastNodeIdLongRange, (ushort)777).ThrowIfFailure();
        editor.Set(NvmProperties.RfConfig, editor.Get(NvmProperties.RfConfig).ValueOrThrow() with { TxPower = 14 }).ThrowIfFailure();
        editor.Set(NvmProperties.LongRangeNodeInfo(257), new NvmDeviceInfo { GenericDeviceClass = 5 }).ThrowIfFailure();
        editor.Delete(NvmProperties.LongRangeNodeInfo(256)).ThrowIfFailure();
        editor.Set(NvmProperties.LongRangeNodeIds, [257, 300]).ThrowIfFailure();

        editor = Reopen(editor);
        Assert.Equal("Stick", editor.Get(NvmProperties.ApplicationName).ValueOrThrow());
        Assert.Equal("7.22.1", editor.Get(NvmProperties.ApplicationVersion).ValueOrThrow());
        Assert.Equal(1, editor.Get(NvmProperties.ApplicationFileFormat).ValueOrThrow());
        Assert.False(editor.Get(NvmProperties.IsListening).ValueOrThrow());
        Assert.Equal(14, editor.Get(NvmProperties.RfConfig).ValueOrThrow().TxPower);
        Assert.Equal(777, editor.Get(NvmProperties.LastNodeIdLongRange).ValueOrThrow());
        Assert.Equal([257, 300], editor.Get(NvmProperties.LongRangeNodeIds).ValueOrThrow());
        Assert.Equal(5, editor.Get(NvmProperties.LongRangeNodeInfo(257)).ValueOrThrow().GenericDeviceClass);
        Assert.True(editor.Get(NvmProperties.LongRangeNodeInfo(256)).IsFailure);
        // Slots without a node stay empty (zwave-js fills them with 1F FF FF).
        Assert.All(editor.GetFile(Nvm3Files.LongRangeNodeInfoFile(256)).ValueOrThrow()[6..(44 * 3)], b => Assert.Equal(0xFF, b));

        editor.Delete(NvmProperties.LongRangeNodeInfo(257)).ThrowIfFailure();
        editor.Delete(NvmProperties.LongRangeNodeInfo(300)).ThrowIfFailure();
        Assert.DoesNotContain(Nvm3Files.LongRangeNodeInfoFile(256), editor.FileIds); // nothing left in it
    }

    [Fact]
    public void Values_of_the_500_series_can_be_changed()
    {
        var editor = Open500();
        editor.Set(NvmProperties.LearnedHomeId, 5u).ThrowIfFailure();
        editor.Set(NvmProperties.CommandClasses, [CommandClasses.Basic]).ThrowIfFailure();
        editor.Set(NvmProperties.PowerLevelLow, [7, 8, 9]).ThrowIfFailure();
        editor.Set(NvmProperties.PowerModeWutTimeout, 10u).ThrowIfFailure();
        editor.Delete(NvmProperties.ApplicationData).ThrowIfFailure();

        editor = Reopen(editor);
        Assert.Equal(5u, editor.Get(NvmProperties.LearnedHomeId).ValueOrThrow());
        Assert.Equal([CommandClasses.Basic], editor.Get(NvmProperties.CommandClasses).ValueOrThrow());
        Assert.Equal([7, 8, 9], editor.Get(NvmProperties.PowerLevelLow).ValueOrThrow());
        Assert.Equal(10u, editor.Get(NvmProperties.PowerModeWutTimeout).ValueOrThrow());
        Assert.All(editor.Get(NvmProperties.ApplicationData).ValueOrThrow(), b => Assert.Equal(0xFF, b));
    }

    [Fact]
    public void What_an_NVM_does_not_have_is_an_error()
    {
        var e700 = Open700();
        var e500 = Open500();
        Assert.Equal(ZWaveErrors.NvmObjectNotFound, e700.Get(NvmProperties.WatchdogStarted).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, e700.Set(NvmProperties.WatchdogStarted, (byte)1).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmObjectNotFound, e500.Get(NvmProperties.RfConfig).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, e500.Set(NvmProperties.IsListening, true).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, e500.Set(NvmProperties.ProtocolVersion, "6.08").Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, e500.Delete(NvmProperties.HomeId).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, e500.GetFile(102).Error!.Code);
        Assert.Equal(ZWaveErrors.NvmNotSupported, Open500("4.62").Set(NvmProperties.PowerMode, (byte)1).Error!.Code); // not in that layout
        Assert.Empty(e500.FileIds);
        Assert.False(e700.HasPendingChanges || e500.HasPendingChanges);
        // Values that share a file need it.
        e700.Delete(NvmProperties.HomeId).ThrowIfFailure();
        Assert.Equal(ZWaveErrors.NvmObjectNotFound, e700.Set(NvmProperties.NodeId, (ushort)1).Error!.Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => NvmProperties.NodeInfo(233));
        Assert.Throws<ArgumentOutOfRangeException>(() => NvmProperties.LongRangeNodeInfo(255));
        Assert.Equal(ZWaveErrors.NvmNotSupported, NvmEditor.Open(new byte[100]).Error!.Code);
    }

    [Fact]
    public void Files_can_be_changed_and_a_failed_commit_changes_nothing()
    {
        var editor = Open700();
        var before = editor.ToArray();
        editor.SetFile(Nvm3Files.ApplicationData, new byte[] { 9 }).ThrowIfFailure();
        Assert.Equal([9], editor.GetFile(Nvm3Files.ApplicationData).ValueOrThrow());
        Assert.Equal(before, editor.ToArray()); // not until Commit

        editor.SetFile(0x12345, new byte[] { 1 }).ThrowIfFailure();
        Assert.Equal(ZWaveErrors.NvmModelInvalid, editor.Commit().Error!.Code); // which area it belongs to is not known
        Assert.Equal(before, editor.ToArray());
        Assert.True(editor.HasPendingChanges);

        editor.SetFile(Nvm3Files.ApplicationData, new byte[12000]).ThrowIfFailure();
        editor.DeleteFile(0x12345).ThrowIfFailure();
        Assert.Equal(ZWaveErrors.NvmObjectNotFound, editor.DeleteFile(0x12345).Error!.Code);
        Assert.True(editor.Commit().IsFailure);

        // On the 800 series every file goes to the same area.
        var shared = Open700(shared: true);
        shared.SetFile(0x12345, new byte[] { 1 }).ThrowIfFailure();
        Assert.Equal([1], Reopen(shared).GetFile(0x12345).ValueOrThrow());
    }
}
