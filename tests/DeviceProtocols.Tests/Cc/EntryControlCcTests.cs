using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class EntryControlCcTests
{
    // Vectors from zwave-js packages/zwave-js/src/lib/test/cc/EntryControlCC.test.ts.
    private const string AsciiNotification = "6F010102031031323334FFFFFFFFFFFFFFFFFFFFFFFF";

    [Fact]
    public void Notification_parses_padded_ascii()
    {
        var n = CcTest.Parse<EntryControlNotification>(AsciiNotification);
        Assert.Equal(1, n.SequenceNumber);
        Assert.Equal(EntryControlDataType.Ascii, n.DataType);
        Assert.Equal(EntryControlEventType.DisarmAll, n.EventType);
        Assert.Equal("1234", n.EventData);
    }

    [Fact]
    public void Notification_serializes_with_padding()
    {
        var n = new EntryControlNotification(1, EntryControlDataType.Ascii, EntryControlEventType.DisarmAll, "1234");
        Assert.Equal(AsciiNotification, CcTest.Hex(n));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new EntryControlNotification(1, EntryControlDataType.Md5, EntryControlEventType.Rfid, new byte[] { 1, 2 })));
    }

    [Fact]
    public void Notification_without_data_has_data_type_none_and_raw_stays_bytes()
    {
        var none = CcTest.Parse<EntryControlNotification>("6F0105020200");
        Assert.Equal(EntryControlDataType.None, none.DataType);
        Assert.Null(none.EventData);

        var raw = CcTest.Parse<EntryControlNotification>("6F0106010E03AABBCC");
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, raw.EventData);

        Assert.NotNull(CcTest.Parse<UnknownCommand>("6F010603010201AA").Reason); // MD5 must be 16 bytes
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6F0106020201C1").Reason);   // not ASCII
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6F0106010E05AABB").Reason); // truncated data
    }

    [Fact]
    public void Notification_is_a_stateless_event_and_hides_pins()
    {
        var n = CcTest.Parse<EntryControlNotification>("6F010702020431323334");
        var v = Assert.Single(n.GetValues());
        Assert.True(v.IsEvent);
        Assert.True(v.Metadata!.Stateless);
        Assert.Equal(EntryControlCc.NotificationEvent(), v.Id);
        var args = Assert.IsType<EntryControlNotificationArgs>(v.Value);
        Assert.Equal("Enter", args.EventTypeLabel);
        Assert.Equal("1234", args.EventData);
        Assert.DoesNotContain("1234", args.ToString());
        Assert.DoesNotContain("1234", n.ToString());
        Assert.Contains("****", n.ToString());
    }

    [Fact]
    public void Configuration_commands()
    {
        Assert.Equal("6F07", CcTest.Hex(new EntryControlConfigurationGet()));
        Assert.Equal("6F060102", CcTest.Hex(new EntryControlConfigurationSet(1, 2)));
        Assert.Equal(2, CcTest.Parse<EntryControlConfigurationSet>("6F060102").KeyCacheTimeout);

        var report = CcTest.Parse<EntryControlConfigurationReport>("6F080102");
        Assert.Equal(1, report.KeyCacheSize);
        Assert.Equal(2, report.KeyCacheTimeout);
        var values = CcTest.Values(report);
        Assert.Equal(1, values[EntryControlCc.KeyCacheSize()]);
        Assert.Equal(2, values[EntryControlCc.KeyCacheTimeout()]);
        Assert.True(new EntryControlConfigurationGet().IsExpectedReport(report));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6F080002").Reason);
    }

    [Fact]
    public void Event_supported_report()
    {
        Assert.Equal("6F04", CcTest.Hex(new EntryControlEventSupportedGet()));
        var r = CcTest.Parse<EntryControlEventSupportedReport>("6F050104046800000201140209");
        Assert.Equal([EntryControlDataType.Ascii], r.SupportedDataTypes);
        Assert.Equal([EntryControlEventType.DisarmAll, EntryControlEventType.ArmAway, EntryControlEventType.ArmHome, EntryControlEventType.Cancel],
            r.SupportedEventTypes);
        Assert.Equal(1, r.MinKeyCacheSize);
        Assert.Equal(20, r.MaxKeyCacheSize);
        Assert.Equal(2, r.MinKeyCacheTimeout);
        Assert.Equal(9, r.MaxKeyCacheTimeout);
        Assert.Equal(new[] { 3, 5, 6, 25 }, CcTest.Values(r)[EntryControlCc.SupportedEventTypes()]);
        Assert.Equal("6F050104046800000201140209", CcTest.Hex(r));
    }

    [Fact]
    public void Key_supported_report()
    {
        Assert.Equal("6F02", CcTest.Hex(new EntryControlKeySupportedGet()));
        var r = CcTest.Parse<EntryControlKeySupportedReport>("6F03015A");
        Assert.Equal([1, 3, 4, 6], r.SupportedKeys);
        Assert.Equal(r.SupportedKeys, CcTest.Values(r)[EntryControlCc.SupportedKeys()]);
        Assert.Equal("6F03015A", CcTest.Hex(r));
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.EntryControl)!;
        Assert.Equal(1, def.ImplementedVersion);
        var set = Assert.IsType<EntryControlConfigurationSet>(def.SetValue!(EntryControlCc.KeyCacheSize(), 4, ValueSetOptions.None));
        Assert.Equal(4, set.KeyCacheSize);
        Assert.Equal(2, set.KeyCacheTimeout);
        Assert.Throws<ArgumentException>(() => def.SetValue(EntryControlCc.KeyCacheTimeout(), 5, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(EntryControlCc.KeyCacheSize(), "x", ValueSetOptions.None));
        Assert.Null(def.SetValue(EntryControlCc.SupportedKeys(), 1, ValueSetOptions.None));
        Assert.IsType<EntryControlConfigurationGet>(def.PollValue!(EntryControlCc.KeyCacheTimeout()));
        Assert.Null(def.PollValue(EntryControlCc.SupportedKeys()));
    }

    [Fact]
    public void Key_cache_timeout_is_sent_with_the_stored_size()
    {
        var def = CcRegistry.Get(CommandClasses.EntryControl)!;
        var options = new ValueSetOptions { StoredValues = new Dictionary<ValueId, object?> { [EntryControlCc.KeyCacheSize(1)] = 8 } };
        Assert.Equal("6F060805", CcTest.Hex(def.SetValue!(EntryControlCc.KeyCacheTimeout(1), 5, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue!(EntryControlCc.KeyCacheTimeout(0), 5, options)); // other endpoint: size unknown
        Assert.Throws<ArgumentException>(() => def.SetValue!(EntryControlCc.KeyCacheTimeout(1), 256, options));
        Assert.Throws<ArgumentException>(() => def.SetValue!(EntryControlCc.KeyCacheSize(1), 33, options));
        Assert.Throws<ArgumentException>(() => def.SetValue!(EntryControlCc.KeyCacheSize(1), 0, options));
    }

    [Fact]
    public void Ascii_data_that_is_only_padding_is_invalid() => CcTest.Parse<UnknownCommand>("6F0101020202FFFF");
}
