using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class DoorLockLoggingCcTests
{
    [Fact]
    public void Records_supported()
    {
        var get = new DoorLockLoggingRecordsSupportedGet();
        Assert.Equal("4C01", CcTest.Hex(get));
        var report = CcTest.Parse<DoorLockLoggingRecordsSupportedReport>("4C0214");
        Assert.Equal(20, report.RecordsCount);
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal("4C0214", CcTest.Hex(report));
        Assert.Equal(20, CcTest.Values(report)[DoorLockLoggingCc.RecordsCount()]);
    }

    [Fact]
    public void Record_get_matches_the_record_or_the_latest()
    {
        Assert.Equal("4C0301", CcTest.Hex(new DoorLockLoggingRecordGet(1)));
        Assert.Equal(1, CcTest.Parse<DoorLockLoggingRecordGet>("4C0301").RecordNumber);
        var report = CcTest.Parse<DoorLockLoggingRecordReport>("4C040707C50C1B2A281E010100");
        Assert.True(new DoorLockLoggingRecordGet(7).IsExpectedReport(report));
        Assert.True(new DoorLockLoggingRecordGet().IsExpectedReport(report));
        Assert.False(new DoorLockLoggingRecordGet(6).IsExpectedReport(report));
    }

    [Fact]
    public void Record_report()
    {
        // zwave-js test vector
        var report = CcTest.Parse<DoorLockLoggingRecordReport>("4C040707C50C1B2A281E01010000");
        Assert.Equal(7, report.RecordNumber);
        var record = report.Record!;
        Assert.Equal(DoorLockLoggingEventType.LockCode, record.EventType);
        Assert.Equal("Locked via Access Code", record.Label);
        Assert.Equal(new DateTime(1989, 12, 27, 10, 40, 30), record.Timestamp);
        Assert.Equal(1, record.UserId);
        Assert.Null(record.UserCode);
        Assert.Empty(report.GetValues());
        Assert.Equal("4C040707C50C1B2A281E010100", CcTest.Hex(report));
    }

    [Fact]
    public void Record_report_with_user_code_masks_it()
    {
        var report = CcTest.Parse<DoorLockLoggingRecordReport>("4C040107E9010229000002030431323334");
        Assert.Equal("1234", report.Record!.UserCode);
        Assert.Equal(DoorLockLoggingEventType.UnlockCode, report.Record.EventType);
        Assert.Equal(new DateTime(2025, 1, 2, 9, 0, 0), report.Record.Timestamp);
        Assert.DoesNotContain("1234", report.ToString());
        Assert.Contains("****", report.ToString());
        Assert.Equal("4C040107E9010229000002030431323334", CcTest.Hex(report));

        var binary = CcTest.Parse<DoorLockLoggingRecordReport>("4C040107E901022900000203020102");
        Assert.Equal(new byte[] { 1, 2 }, binary.Record!.UserCode);
    }

    [Fact]
    public void Empty_and_invalid_records()
    {
        var empty = CcTest.Parse<DoorLockLoggingRecordReport>("4C040300000000000000000000");
        Assert.Null(empty.Record);
        Assert.Equal("4C040300000000000000000000", CcTest.Hex(empty));
        CcTest.Parse<UnknownCommand>("4C040107E901022900000203"); // too short
        CcTest.Parse<UnknownCommand>("4C040107E9010229000002030B" + new string('3', 22)); // code longer than 10
        CcTest.Parse<UnknownCommand>("4C040107E90102290000020304313233"); // code truncated
    }

    [Theory]
    [InlineData(DoorLockLoggingEventType.UnlockRemoteCodeOutOfSchedule, "Out of Schedule Unlock Attempt via Remote Access Code")]
    [InlineData(DoorLockLoggingEventType.NewBattery, "New Battery Installed")]
    [InlineData((DoorLockLoggingEventType)0x42, "Unknown 0x42")]
    public void Event_labels(DoorLockLoggingEventType type, string label) => Assert.Equal(label, DoorLockLoggingCc.EventTypeLabel(type));

    [Fact]
    public async Task Interview_queries_the_record_count()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.DoorLockLogging, 1, cc => cc is DoorLockLoggingRecordsSupportedGet ? "4C0201" : null);
        var result = await CcRegistry.Get(CommandClasses.DoorLockLogging)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(1, ctx.Values[DoorLockLoggingCc.RecordsCount()]);
        Assert.Contains("supports 1 record", ctx.Logs);
        Assert.Null(CcRegistry.Get(CommandClasses.DoorLockLogging)!.SetValue);
    }

    [Theory]
    [InlineData("0000" + "00" + "00", 1899, 11, 30)] // clock never set
    [InlineData("07E9" + "02" + "1E", 2025, 3, 2)]    // February 30th
    [InlineData("07E9" + "0D" + "01", 2026, 1, 1)]    // month 13
    public void Records_with_an_impossible_date_are_read_like_a_javascript_date(string date, int year, int month, int day)
    {
        var report = CcTest.Parse<DoorLockLoggingRecordReport>("4C0401" + date + "200000" + "080000");
        Assert.Equal(new DateTime(year, month, day), report.Record!.Timestamp);
        Assert.Equal(DoorLockLoggingEventType.LockManual, report.Record.EventType);
    }
}
