using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace DeviceProtocols.Tests;

/// <summary>The serial trace decoder, with frames captured from a real 500-series stick and a Mini Keypad RFID.</summary>
public sealed class SerialTraceTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 10, 23, 7, 32, TimeSpan.Zero);

    private static SerialTraceEntry In(string hex) => SerialTraceDecoder.Frame(TraceDirection.In, Convert.FromHexString(hex), T);
    private static SerialTraceEntry Out(string hex) => SerialTraceDecoder.Frame(TraceDirection.Out, Convert.FromHexString(hex), T);

    [Fact]
    public void Handshakes_are_named()
    {
        Assert.Equal("ACK", In("06").Summary);
        Assert.Equal("NAK", In("15").Summary);
        Assert.Equal("CAN", Out("18").Summary);
        Assert.Equal(TraceKind.Handshake, In("06").Kind);
    }

    [Fact]
    public void Send_data_names_node_command_class_and_callback()
    {
        // Wake Up "No More Information" to node 12 (sending the keypad back to sleep).
        var e = Out("010900130C028408250A48");
        Assert.Equal(TraceKind.Frame, e.Kind);
        Assert.Equal("REQ SendData node 12 · WakeUp 0x08 · cb 0x0A", e.Summary);
        Assert.Equal((ushort)12, e.NodeId);
        Assert.Equal("SendData", e.Function);
        Assert.Equal("01 09 00 13 0C 02 84 08 25 0A 48", e.Hex);
        Assert.Equal("» REQ SendData node 12 · WakeUp 0x08 · cb 0x0A | 01 09 00 13 0C 02 84 08 25 0A 48", e.ToString());
    }

    [Fact]
    public void Received_commands_and_callbacks_are_described()
    {
        // The keypad's "Keypad unlock operation, user 1" (Notification Report) as an application command.
        var unlock = In("0112000400" + "0C0A" + "710500000" + "0FF060601" + "01C100A5");
        Assert.Equal("REQ ApplicationCommand node 12 · Notification 0x05", unlock.Summary);
        Assert.Equal((ushort)12, unlock.NodeId);

        // SendData callback: callback ID 0x0A, transmit OK.
        var callback = In("01" + "1800130A00" + "00" + "02" + "00" + "C3" + "7F" + "7F7F7F010103" + "00000000" + "02" + "01" + "00" + "003F");
        Assert.StartsWith("REQ SendData callback cb 0x0A · OK", callback.Summary, StringComparison.Ordinal);

        Assert.Equal("RES SendData accepted", In("0104011301E8").Summary);
    }

    [Fact]
    public void Encrypted_and_unknown_payloads_are_named_without_decoding()
    {
        Assert.Equal("Security2 encapsulation (encrypted)", SerialTraceDecoder.CcName([0x9F, 0x03, 0x01, 0x02]));
        Assert.Equal("Security encapsulation (encrypted)", SerialTraceDecoder.CcName([0x98, 0x81, 0x00]));
        Assert.Equal("CC 0xEE 0x01", SerialTraceDecoder.CcName([0xEE, 0x01]));
        Assert.Equal(TraceKind.Discarded, SerialTraceDecoder.Frame(TraceDirection.In, [0x42, 0x43], T, discarded: true).Kind);
    }

    [Fact]
    public void Commands_show_their_own_fields()
    {
        var report = new UserCodeReport(3, UserIdStatus.Enabled, new byte[] { 0x0A, 0x1B, 0x2C }) { NodeId = 12 };
        var e = SerialTraceDecoder.Command(TraceDirection.In, report, T);
        Assert.Equal(TraceKind.Command, e.Kind);
        Assert.Equal((ushort)12, e.NodeId);
        Assert.StartsWith("node 12 UserCodeReport ", e.Summary, StringComparison.Ordinal);
        Assert.Contains("userId=3", e.Summary, StringComparison.Ordinal);
        Assert.Contains("Enabled", e.Summary, StringComparison.Ordinal);
        Assert.Equal("", e.Hex);
    }

    [Fact]
    public void Commands_show_their_plain_bytes_when_given()
    {
        var report = new UserCodeReport(3, UserIdStatus.Enabled, new byte[] { 0x0A }) { NodeId = 12 };
        var e = SerialTraceDecoder.Command(TraceDirection.In, report, T, new byte[] { 0x63, 0x03, 0x03, 0x01, 0x0A });
        Assert.Equal("63 03 03 01 0A", e.Hex);
        Assert.EndsWith("| 63 03 03 01 0A", e.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Network_keys_never_reach_the_trace()
    {
        var key = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");
        var s2 = new Security2NetworkKeyReport(SecurityClass.S2Authenticated, key) { NodeId = 9 };
        var s0 = new SecurityNetworkKeySet(key) { NodeId = 9 };
        foreach (CommandClass command in new CommandClass[] { s2, s0 })
        {
            var e = SerialTraceDecoder.Command(TraceDirection.Out, command, T, new byte[] { 0x9F, 0x0A, 0x00, 0x11, 0x22 });
            Assert.Contains("networkKey=(hidden)", e.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("00112233", e.ToString(), StringComparison.Ordinal);
            Assert.Equal("", e.Hex);
        }
    }
}
