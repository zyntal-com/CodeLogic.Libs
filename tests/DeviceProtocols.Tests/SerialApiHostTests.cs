using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

public class SerialApiHostTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(200),
        Response = TimeSpan.FromMilliseconds(300),
        SendDataCallback = TimeSpan.FromMilliseconds(600),
        SendDataAbort = TimeSpan.FromMilliseconds(300),
    };

    private sealed class ResponseRequest(FunctionType function) : SerialApiRequest
    {
        public override FunctionType Function => function;
        public override bool ExpectsResponse => true;
        protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }
    }

    private sealed class OkResponse(SerialMessage raw) : ISerialApiMessage, ISuccessIndicator
    {
        public SerialMessage Raw => raw;
        public bool IsOk => raw.Payload.Span[0] != 0;
    }

    private sealed class OkCallback(SerialMessage raw) : ISerialApiMessage, ISuccessIndicator, IMultiStageCallback
    {
        public SerialMessage Raw => raw;
        public bool IsOk => raw.Payload.Span[1] is 0x00 or 0x21;
        public bool IsFinal => raw.Payload.Span[1] != 0x21;
    }

    private sealed class CallbackRequest(FunctionType function, bool withResponse, bool sendData = false) : SerialApiRequest
    {
        public override FunctionType Function => function;
        public override bool ExpectsResponse => withResponse;
        public override bool ExpectsCallback => true;
        public override bool IsSendData => sendData;
        protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.Byte(0x02).Byte(CallbackId);
        public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => new OkResponse(message);
        public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => new OkCallback(message);
    }

    private static async Task<SerialApiHost> StartAsync(FakeController fake)
    {
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        return host;
    }

    private static byte CallbackIdOf(SerialMessage request) => request.Payload.Span[^1];

    [Fact]
    public async Task Response_is_returned_and_ACKed()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                c.SendResponse(FunctionType.GetControllerVersion, [.. "Z-Wave 7.21"u8, 0x00, 0x01]);
                return Task.CompletedTask;
            },
        };
        await using var host = await StartAsync(fake);

        var result = (await host.ExecuteAsync(new ResponseRequest(FunctionType.GetControllerVersion))).ValueOrThrow();

        Assert.True(result.IsOk);
        Assert.Equal(FunctionType.GetControllerVersion, result.Response!.Raw.Function);
        await WaitUntilAsync(() => fake.HostHeaders.Contains((byte)SerialFrameHeader.Ack));
    }

    [Fact]
    public async Task NAK_fails_without_retry()
    {
        await using var fake = new FakeController();
        fake.HeaderReplies.Enqueue((byte)SerialFrameHeader.Nak);
        await using var host = await StartAsync(fake);

        var result = await host.ExecuteAsync(new ResponseRequest(FunctionType.GetControllerId));

        Assert.Equal(ZWaveErrors.Nak, result.Error?.Code);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task CAN_is_retried()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                c.SendResponse(FunctionType.GetControllerId, 0xC0, 0xFF, 0xEE, 0x01, 0x01);
                return Task.CompletedTask;
            },
        };
        fake.HeaderReplies.Enqueue((byte)SerialFrameHeader.Can);
        await using var host = await StartAsync(fake);

        var result = await host.ExecuteAsync(new ResponseRequest(FunctionType.GetControllerId));

        Assert.True(result.ValueOrThrow().IsOk);
        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task Missing_ACK_is_retried_then_fails()
    {
        await using var fake = new FakeController();
        for (var i = 0; i < 3; i++) fake.HeaderReplies.Enqueue(0);
        await using var host = await StartAsync(fake);

        var result = await host.ExecuteAsync(new ResponseRequest(FunctionType.GetControllerId));

        Assert.Equal(ZWaveErrors.AckTimeout, result.Error?.Code);
        Assert.Equal(3, fake.Requests.Count);
    }

    [Fact]
    public async Task Missing_response_times_out()
    {
        await using var fake = new FakeController();
        await using var host = await StartAsync(fake);

        var result = await host.ExecuteAsync(new ResponseRequest(FunctionType.GetControllerId));

        Assert.Equal(ZWaveErrors.ResponseTimeout, result.Error?.Code);
    }

    [Fact]
    public async Task Callback_is_matched_by_callback_id_and_strangers_go_to_unsolicited()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                var id = CallbackIdOf(msg);
                c.SendResponse(msg.Function, 0x01);
                c.SendRequest(FunctionType.ApplicationCommand, 0x00, 0x05, 0x03, 0x20, 0x03, 0xFF); // a node report in between
                c.SendRequest(msg.Function, (byte)(id + 1), 0x00);                                   // someone else's callback
                c.SendRequest(msg.Function, id, 0x00);
                return Task.CompletedTask;
            },
        };
        await using var host = await StartAsync(fake);

        var result = (await host.ExecuteAsync(new CallbackRequest(FunctionType.SendData, withResponse: true, sendData: true))).ValueOrThrow();

        Assert.True(result.IsOk);
        Assert.Equal(CallbackIdOf(fake.Requests[0]), result.Callback!.Raw.Payload.Span[0]);
        var first = await ReadUnsolicitedAsync(host);
        var second = await ReadUnsolicitedAsync(host);
        Assert.Equal(FunctionType.ApplicationCommand, first.Function);
        Assert.Equal(FunctionType.SendData, second.Function);
    }

    [Fact]
    public async Task Callback_that_overtakes_the_response_is_kept()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                c.SendRequest(msg.Function, CallbackIdOf(msg), 0x00);
                c.SendResponse(msg.Function, 0x01);
                return Task.CompletedTask;
            },
        };
        await using var host = await StartAsync(fake);

        var result = (await host.ExecuteAsync(new CallbackRequest(FunctionType.SendData, withResponse: true))).ValueOrThrow();

        Assert.True(result.IsOk);
        Assert.NotNull(result.Response);
        Assert.NotNull(result.Callback);
    }

    [Fact]
    public async Task Failed_callback_and_failed_response_are_reported_as_status()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                c.SendResponse(msg.Function, 0x01);
                c.SendRequest(msg.Function, CallbackIdOf(msg), 0x01); // NoAck
                return Task.CompletedTask;
            },
        };
        await using var host = await StartAsync(fake);
        var result = (await host.ExecuteAsync(new CallbackRequest(FunctionType.SendData, withResponse: true))).ValueOrThrow();
        Assert.Equal(SerialCommandStatus.CallbackNok, result.Status);

        fake.OnRequest = (msg, c) =>
        {
            c.SendResponse(msg.Function, 0x00);
            return Task.CompletedTask;
        };
        result = (await host.ExecuteAsync(new CallbackRequest(FunctionType.SendData, withResponse: true))).ValueOrThrow();
        Assert.Equal(SerialCommandStatus.ResponseNok, result.Status);
    }

    [Fact]
    public async Task Multi_stage_callbacks_wait_for_the_final_one()
    {
        await using var fake = new FakeController
        {
            OnRequest = async (msg, c) =>
            {
                var id = CallbackIdOf(msg);
                c.SendRequest(msg.Function, id, 0x21); // started
                await Task.Delay(100);
                c.SendRequest(msg.Function, id, 0x22); // done
            },
        };
        await using var host = await StartAsync(fake);

        var result = (await host.ExecuteAsync(new CallbackRequest(FunctionType.RequestNodeNeighborUpdate, withResponse: false))).ValueOrThrow();

        Assert.Equal(0x22, result.Callback!.Raw.Payload.Span[1]);
    }

    [Fact]
    public async Task SendData_without_callback_is_aborted_then_times_out()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                if (msg.Function == FunctionType.SendData) c.SendResponse(msg.Function, 0x01);
                return Task.CompletedTask;
            },
        };
        await using var host = await StartAsync(fake);

        var result = await host.ExecuteAsync(new CallbackRequest(FunctionType.SendData, withResponse: true, sendData: true));

        Assert.Equal(ZWaveErrors.CallbackTimeout, result.Error?.Code);
        Assert.Contains(fake.Requests, r => r.Function == FunctionType.SendDataAbort);
    }

    [Fact]
    public async Task Bad_checksum_is_NAKed_and_garbage_is_skipped()
    {
        await using var fake = new FakeController();
        await using var host = await StartAsync(fake);

        fake.Send([0xAA, 0x01, 0x05, 0x00, 0x47, 0x04, 0x20, 0x98]); // garbage, then a frame with a wrong checksum
        fake.SendRequest(FunctionType.ApplicationUpdateRequest, 0x84, 0x05);

        await WaitUntilAsync(() => fake.HostHeaders.Count >= 2);
        Assert.Equal([(byte)SerialFrameHeader.Nak, (byte)SerialFrameHeader.Ack], fake.HostHeaders);
        Assert.Equal(FunctionType.ApplicationUpdateRequest, (await ReadUnsolicitedAsync(host)).Function);
    }

    [Fact]
    public async Task Losing_the_connection_fails_the_running_command_and_raises_the_event()
    {
        await using var fake = new FakeController();
        await using var host = await StartAsync(fake);
        var lost = new TaskCompletionSource();
        host.ConnectionLost += _ => lost.TrySetResult();

        var pending = host.ExecuteAsync(new CallbackRequest(FunctionType.SendData, withResponse: false));
        await WaitUntilAsync(() => fake.Requests.Count == 1);
        fake.Unplug();

        Assert.Equal(DeviceProtocolsErrors.NotConnected, (await pending).Error?.Code);
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(host.IsRunning);
    }

    [Fact]
    public async Task Callback_ids_wrap_from_255_to_1()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                c.SendRequest(msg.Function, CallbackIdOf(msg), 0x00);
                return Task.CompletedTask;
            },
        };
        await using var host = await StartAsync(fake);

        for (var i = 0; i < 256; i++)
            (await host.ExecuteAsync(new CallbackRequest(FunctionType.AssignReturnRoute, withResponse: false))).ValueOrThrow();

        var ids = fake.Requests.Select(CallbackIdOf).ToList();
        Assert.Equal(1, ids[0]);
        Assert.Equal(255, ids[254]);
        Assert.Equal(1, ids[255]);
    }

    private static async Task<SerialMessage> ReadUnsolicitedAsync(SerialApiHost host)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        return await host.Unsolicited.ReadAsync(cts.Token);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(2);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(10);
        }
    }
}
