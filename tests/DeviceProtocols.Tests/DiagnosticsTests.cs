using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Misc;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>
/// Diagnostics, TX power and region messages (zwave-js serialapi/misc/GetBackgroundRSSIMessages.ts,
/// SetRFReceiveModeMessages.ts, transport/SendTestFrameMessages.ts, capability/SerialAPISetupMessages.ts). zwave-js
/// has no byte-vector tests for these; the frames follow the Host API layouts its parsers implement.
/// </summary>
public class DiagnosticsTests
{
    private static SerialMessage Response(FunctionType function, string hex) => new(MessageType.Response, function, Convert.FromHexString(hex));

    private static T ParseResponse<T>(SerialApiRequest request, string hex)
    {
        var message = Response(request.Function, hex);
        Assert.True(request.IsExpectedResponse(message));
        return Assert.IsType<T>(request.ParseResponse(message, new SerialApiContext()));
    }

    private static string PayloadOf(SerialApiRequest request, SerialApiContext? context = null) =>
        Convert.ToHexString(request.ToMessage(context ?? new SerialApiContext()).Payload.Span);

    // ── Messages ────────────────────────────────────────────────────────────────

    [Fact]
    public void Background_rssi_parses_two_to_four_channels()
    {
        var request = new GetBackgroundRssiRequest();
        Assert.Equal("", PayloadOf(request));
        var two = ParseResponse<GetBackgroundRssiResponse>(request, "B5B8");
        Assert.Equal((sbyte)-75, two.RssiChannel0);
        Assert.Equal((sbyte)-72, two.RssiChannel1);
        Assert.Null(two.RssiChannel2);

        var four = ParseResponse<GetBackgroundRssiResponse>(request, "B5B87F7D");
        Assert.Equal((sbyte)RssiError.NotAvailable, four.RssiChannel2);
        Assert.True(GetBackgroundRssiResponse.IsRssiError(four.RssiChannel3!.Value));
        Assert.False(GetBackgroundRssiResponse.IsRssiError(four.RssiChannel0));
        Assert.Throws<PayloadTooShortException>(() => request.ParseResponse(Response(FunctionType.GetBackgroundRssi, "B5"), new SerialApiContext()));
    }

    [Fact]
    public void Set_rf_receive_mode()
    {
        Assert.Equal("01", PayloadOf(new SetRFReceiveModeRequest(true)));
        Assert.Equal("00", PayloadOf(new SetRFReceiveModeRequest(false)));
        Assert.True(ParseResponse<SetRFReceiveModeResponse>(new SetRFReceiveModeRequest(true), "01").IsOk);
        Assert.False(ParseResponse<SetRFReceiveModeResponse>(new SetRFReceiveModeRequest(true), "00").IsOk);
    }

    [Fact]
    public void Send_test_frame_encodes_node_powerlevel_and_callback()
    {
        var request = new SendTestFrameRequest(5, Powerlevel.Minus3dBm) { CallbackId = 0x2A };
        Assert.Equal("05032A", PayloadOf(request));
        Assert.Equal("0005032A", PayloadOf(request, new SerialApiContext { NodeIdType = NodeIdType.Long }));
        Assert.True(ParseResponse<WasSentResponse>(request, "01").WasSent);

        var callback = new SerialMessage(MessageType.Request, FunctionType.SendTestFrame, Convert.FromHexString("2A01"));
        Assert.True(request.IsExpectedCallback(callback));
        var report = Assert.IsType<SendTestFrameTransmitReport>(request.ParseCallback(callback, new SerialApiContext()));
        Assert.Equal(TransmitStatus.NoAck, report.TransmitStatus);
        Assert.False(report.IsOk);
    }

    [Fact]
    public void Powerlevel_8_bit()
    {
        var r = ParseResponse<SerialApiSetupGetPowerlevelResponse>(new SerialApiSetupGetPowerlevelRequest(), "080AFB");
        Assert.Equal((1.0, -0.5), (r.Powerlevel, r.Measured0dBm));
        Assert.Equal("08", PayloadOf(new SerialApiSetupGetPowerlevelRequest()));
        Assert.Equal("040AFB", PayloadOf(new SerialApiSetupSetPowerlevelRequest(1.0, -0.5)));
        Assert.Equal("04807F", PayloadOf(new SerialApiSetupSetPowerlevelRequest(-12.8, 12.7)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SerialApiSetupSetPowerlevelRequest(13, 0));
        Assert.True(ParseResponse<SerialApiSetupSuccessResponse>(new SerialApiSetupSetPowerlevelRequest(0, 0), "0401").IsOk);
    }

    [Fact]
    public void Powerlevel_16_bit()
    {
        var r = ParseResponse<SerialApiSetupGetPowerlevelResponse>(new SerialApiSetupGetPowerlevel16BitRequest(), "1300C8FFF6");
        Assert.Equal((20.0, -1.0), (r.Powerlevel, r.Measured0dBm));
        Assert.Equal("1200C8FFF6", PayloadOf(new SerialApiSetupSetPowerlevel16BitRequest(20, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SerialApiSetupSetPowerlevel16BitRequest(0, 11));
    }

    [Fact]
    public void Long_range_maximum_tx_power()
    {
        Assert.Equal(17.0, ParseResponse<SerialApiSetupGetLongRangeMaximumTxPowerResponse>(new SerialApiSetupGetLongRangeMaximumTxPowerRequest(), "0500AA").Limit);
        Assert.Equal(-6.0, ParseResponse<SerialApiSetupGetLongRangeMaximumTxPowerResponse>(new SerialApiSetupGetLongRangeMaximumTxPowerRequest(), "05FFC4").Limit);
        Assert.Equal("0300AA", PayloadOf(new SerialApiSetupSetLongRangeMaximumTxPowerRequest(17)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SerialApiSetupSetLongRangeMaximumTxPowerRequest(21));
    }

    [Fact]
    public void Regions()
    {
        var supported = ParseResponse<SerialApiSetupGetSupportedRegionsResponse>(new SerialApiSetupGetSupportedRegionsRequest(), "1503000109");
        Assert.Equal(new[] { RFRegion.Europe, RFRegion.Usa, RFRegion.UsaLongRange }, supported.SupportedRegions);
        Assert.Throws<PayloadTooShortException>(() => new SerialApiSetupGetSupportedRegionsRequest().ParseResponse(Response(FunctionType.SerialApiSetup, "150300"), new SerialApiContext()));

        Assert.Equal("1609", PayloadOf(new SerialApiSetupGetRegionInfoRequest(RFRegion.UsaLongRange)));
        var info = ParseResponse<SerialApiSetupGetRegionInfoResponse>(new SerialApiSetupGetRegionInfoRequest(RFRegion.UsaLongRange), "16090301");
        Assert.Equal((RFRegion.UsaLongRange, true, true, (RFRegion?)RFRegion.Usa), (info.Region, info.SupportsZWave, info.SupportsLongRange, info.IncludesRegion));
        var eu = ParseResponse<SerialApiSetupGetRegionInfoResponse>(new SerialApiSetupGetRegionInfoRequest(RFRegion.Europe), "160001FE");
        Assert.Null(eu.IncludesRegion);
        Assert.False(eu.SupportsLongRange);

        Assert.Equal("400B", PayloadOf(new SerialApiSetupSetRFRegionRequest(RFRegion.EuropeLongRange)));
    }

    // ── Driver wrappers ─────────────────────────────────────────────────────────

    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

    private static async Task<(FakeController Fake, SerialApiHost Host, ZWaveDriver Driver)> StartAsync(Action<SerialMessage, FakeController> answer)
    {
        var fake = new FakeController
        {
            OnRequest = (m, c) =>
            {
                answer(m, c);
                return Task.CompletedTask;
            },
        };
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host);
        driver.Start(0xC0FFEE01, 1);
        return (fake, host, driver);
    }

    private static async Task StopAsync((FakeController Fake, SerialApiHost Host, ZWaveDriver Driver) rig)
    {
        await rig.Driver.DisposeAsync();
        await rig.Host.DisposeAsync();
        await rig.Fake.DisposeAsync();
    }

    [Fact]
    public async Task Driver_reads_background_rssi_and_toggles_rf()
    {
        var rig = await StartAsync((m, c) =>
        {
            if (m.Function == FunctionType.GetBackgroundRssi) c.SendResponse(FunctionType.GetBackgroundRssi, 0xB5, 0xB8, 0xB0);
            if (m.Function == FunctionType.SetRFReceiveMode) c.SendResponse(FunctionType.SetRFReceiveMode, m.Payload.Span[0]);
        });
        try
        {
            var rssi = (await rig.Driver.GetBackgroundRssiAsync()).ValueOrThrow();
            Assert.Equal((sbyte)-80, rssi.RssiChannel2);
            (await rig.Driver.SetRFReceiveModeAsync(true)).ThrowIfFailure();
            // The fake answers "failed" when asked to turn RF off.
            Assert.Equal(DeviceProtocolsErrors.Refused, (await rig.Driver.SetRFReceiveModeAsync(false)).Error!.Code);
        }
        finally
        {
            await StopAsync(rig);
        }
    }

    [Fact]
    public async Task Driver_sends_a_test_frame_and_returns_the_transmit_status()
    {
        var rig = await StartAsync((m, c) =>
        {
            if (m.Function != FunctionType.SendTestFrame) return;
            var p = m.Payload.Span;
            c.SendResponse(FunctionType.SendTestFrame, 0x01);
            c.SendRequest(FunctionType.SendTestFrame, p[2], (byte)(p[0] == 5 ? 0x00 : 0x01));
        });
        try
        {
            Assert.Equal(TransmitStatus.Ok, (await rig.Driver.SendTestFrameAsync(5, Powerlevel.NormalPower)).ValueOrThrow());
            Assert.Equal(TransmitStatus.NoAck, (await rig.Driver.SendTestFrameAsync(6, Powerlevel.Minus9dBm)).ValueOrThrow());
            Assert.Contains(rig.Fake.Requests, r => r.Function == FunctionType.SendTestFrame && r.Payload.Span[0] == 6 && r.Payload.Span[1] == 9);
        }
        finally
        {
            await StopAsync(rig);
        }
    }

    [Fact]
    public async Task Driver_power_and_region_wrappers()
    {
        var rig = await StartAsync((m, c) =>
        {
            if (m.Function != FunctionType.SerialApiSetup) return;
            var p = m.Payload.Span;
            switch ((SerialApiSetupCommand)p[0])
            {
                case SerialApiSetupCommand.GetPowerlevel: c.SendResponse(FunctionType.SerialApiSetup, 0x08, 0x0A, 0xFB); break;
                case SerialApiSetupCommand.SetPowerlevel: c.SendResponse(FunctionType.SerialApiSetup, 0x04, 0x01); break;
                case SerialApiSetupCommand.GetLongRangeMaximumTxPower: c.SendResponse(FunctionType.SerialApiSetup, 0x05, 0x00, 0xAA); break;
                case SerialApiSetupCommand.SetLongRangeMaximumTxPower: c.SendResponse(FunctionType.SerialApiSetup, 0x03, 0x01); break;
                case SerialApiSetupCommand.GetRFRegion: c.SendResponse(FunctionType.SerialApiSetup, 0x20, 0x00); break;
                case SerialApiSetupCommand.SetRFRegion: c.SendResponse(FunctionType.SerialApiSetup, 0x40, 0x01); break;
                case SerialApiSetupCommand.GetSupportedRegions: c.SendResponse(FunctionType.SerialApiSetup, 0x15, 0x02, 0x00, 0x0B); break;
                case SerialApiSetupCommand.GetRegionInfo: c.SendResponse(FunctionType.SerialApiSetup, 0x16, p[1], 0x03, 0x00); break;
                default: c.SendResponse(FunctionType.SerialApiSetup, 0x00, p[0]); break; // unsupported
            }
        });
        try
        {
            Assert.Equal(new ControllerPowerlevel(1.0, -0.5), (await rig.Driver.GetPowerlevelAsync()).ValueOrThrow());
            (await rig.Driver.SetPowerlevelAsync(1.0, -0.5)).ThrowIfFailure();
            Assert.Equal(DeviceProtocolsErrors.Invalid, (await rig.Driver.SetPowerlevelAsync(30, 0)).Error!.Code);
            Assert.Equal(17.0, (await rig.Driver.GetMaxLongRangePowerlevelAsync()).ValueOrThrow());
            (await rig.Driver.SetMaxLongRangePowerlevelAsync(17)).ThrowIfFailure();
            Assert.Equal(DeviceProtocolsErrors.Invalid, (await rig.Driver.SetMaxLongRangePowerlevelAsync(25)).Error!.Code);
            Assert.Equal(RFRegion.Europe, (await rig.Driver.GetRFRegionAsync()).ValueOrThrow());
            (await rig.Driver.SetRFRegionAsync(RFRegion.Europe)).ThrowIfFailure();
            Assert.Equal(new[] { RFRegion.Europe, RFRegion.EuropeLongRange }, (await rig.Driver.GetSupportedRFRegionsAsync()).ValueOrThrow());
            var info = (await rig.Driver.GetRFRegionInfoAsync(RFRegion.EuropeLongRange)).ValueOrThrow();
            Assert.Equal(new RFRegionInfo(RFRegion.EuropeLongRange, true, true, RFRegion.Europe), info);
        }
        finally
        {
            await StopAsync(rig);
        }
    }
}
