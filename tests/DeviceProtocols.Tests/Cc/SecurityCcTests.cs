using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;

namespace DeviceProtocols.Tests.Cc;

/// <summary>S2 and S0 conversations between two in-memory parties (controller = node 1, device = node 2).</summary>
public class SecurityCcTests
{
    private static readonly byte[] Key = Convert.FromHexString("0102030405060708090A0B0C0D0E0F10");

    private sealed class Party
    {
        public Party(ushort own, SecurityClass granted)
        {
            Manager.SetKey(granted, Key);
            Context = new CcContext
            {
                HomeId = 0xC0FFEE01,
                OwnNodeId = own,
                SecurityManager2 = Manager,
                GetSupportedVersion = (_, _, _) => 2,
                HasSecurityClass = (_, c) => c == granted ? true : null,
                GetHighestSecurityClass = _ => granted,
            };
        }

        public SecurityManager2 Manager { get; } = new();
        public CcContext Context { get; }

        public byte[] Send(CommandClass cc, ushort to)
        {
            cc.NodeId = to;
            return cc.Serialize(Context);
        }

        public CommandClass Receive(byte[] bytes, ushort from) => CcRegistry.Parse(bytes, from, Context);
    }

    private static (Party Controller, Party Device) SyncedPair()
    {
        var controller = new Party(1, SecurityClass.S2Unauthenticated);
        var device = new Party(2, SecurityClass.S2Unauthenticated);
        // The device answers a Nonce Get with its receiver EI.
        var ei = device.Manager.GenerateNonce(1);
        var report = controller.Receive(device.Send(new Security2NonceReport(true, false, ei), 1), 2);
        Assert.IsType<Security2NonceReport>(report);
        Assert.Equal(SpanState.RemoteEi, controller.Manager.GetSpanState(2));
        return (controller, device);
    }

    [Fact]
    public void S2_first_message_carries_the_span_extension_and_decrypts()
    {
        var (controller, device) = SyncedPair();
        var bytes = controller.Send(new Security2MessageEncapsulation(new BinarySwitchGet(), SecurityClass.S2Unauthenticated), 2);
        Assert.Equal(SpanState.Span, controller.Manager.GetSpanState(2));

        var received = Assert.IsType<Security2MessageEncapsulation>(device.Receive(bytes, 1));
        Assert.Contains(received.Extensions, e => e.Type == Security2ExtensionType.Span);
        var inner = Assert.IsType<BinarySwitchGet>(received.Encapsulated);
        Assert.Equal(SecurityClass.S2Unauthenticated, inner.SecurityClass);
        Assert.True(inner.Encapsulation.HasFlag(EncapsulationFlags.Security));
    }

    [Fact]
    public void S2_conversation_continues_both_ways_on_the_established_span()
    {
        var (controller, device) = SyncedPair();
        device.Receive(controller.Send(new Security2MessageEncapsulation(new BinarySwitchGet(), SecurityClass.S2Unauthenticated), 2), 1);

        // Device replies on the SPAN.
        var reply = controller.Receive(device.Send(new Security2MessageEncapsulation(new BinarySwitchReport(true)), 1), 2);
        var report = Assert.IsType<BinarySwitchReport>(Assert.IsType<Security2MessageEncapsulation>(reply).Encapsulated);
        Assert.True(report.CurrentValue);

        var sent = new Security2MessageEncapsulation(new BinarySwitchGet());
        Assert.True(sent.IsExpectedReport(reply));

        // And the controller sends again without a SPAN extension.
        var second = Assert.IsType<Security2MessageEncapsulation>(device.Receive(controller.Send(new Security2MessageEncapsulation(new BinarySwitchSet(false)), 2), 1));
        Assert.DoesNotContain(second.Extensions, e => e.Type == Security2ExtensionType.Span);
        Assert.IsType<BinarySwitchSet>(second.Encapsulated);
    }

    [Fact]
    public void S2_duplicate_sequence_number_is_rejected()
    {
        var (controller, device) = SyncedPair();
        var bytes = controller.Send(new Security2MessageEncapsulation(new BinarySwitchGet(), SecurityClass.S2Unauthenticated), 2);
        device.Receive(bytes, 1);
        var again = Assert.IsType<UnknownCommand>(device.Receive(bytes, 1));
        Assert.Equal(Security2DecodeError.Duplicate, Assert.IsType<Security2DecodeException>(again.Error).Error);
    }

    [Fact]
    public void S2_without_span_reports_no_span()
    {
        var controller = new Party(1, SecurityClass.S2Unauthenticated);
        var device = new Party(2, SecurityClass.S2Unauthenticated);
        var ei = device.Manager.GenerateNonce(1);
        controller.Receive(device.Send(new Security2NonceReport(true, false, ei), 1), 2);
        var bytes = controller.Send(new Security2MessageEncapsulation(new BinarySwitchGet(), SecurityClass.S2Unauthenticated), 2);

        // A third party that never exchanged nonces.
        var stranger = new Party(3, SecurityClass.S2Unauthenticated);
        var result = Assert.IsType<UnknownCommand>(stranger.Receive(bytes, 1));
        Assert.Equal(Security2DecodeError.NoSpan, Assert.IsType<Security2DecodeException>(result.Error).Error);
    }

    [Fact]
    public void S2_wrong_key_cannot_decode()
    {
        var controller = new Party(1, SecurityClass.S2Unauthenticated);
        var device = new Party(2, SecurityClass.S2Unauthenticated);
        device.Manager.SetKey(SecurityClass.S2Unauthenticated, new byte[16]);
        var ei = device.Manager.GenerateNonce(1);
        controller.Receive(device.Send(new Security2NonceReport(true, false, ei), 1), 2);
        var bytes = controller.Send(new Security2MessageEncapsulation(new BinarySwitchGet(), SecurityClass.S2Unauthenticated), 2);
        var result = Assert.IsType<UnknownCommand>(device.Receive(bytes, 1));
        Assert.Equal(Security2DecodeError.CannotDecode, Assert.IsType<Security2DecodeException>(result.Error).Error);
        Assert.Equal(SpanState.LocalEi, device.Manager.GetSpanState(1));
    }

    [Fact]
    public void S2_nonce_get_and_report_layout()
    {
        var p = new Party(1, SecurityClass.S2Unauthenticated);
        var get = p.Send(new Security2NonceGet(7), 2);
        Assert.Equal("9F0107", Convert.ToHexString(get));
        var ei = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        Assert.Equal("9F020801" + Convert.ToHexString(ei), Convert.ToHexString(p.Send(new Security2NonceReport(true, false, ei, 8), 2)));
    }

    [Fact]
    public void Kex_commands_round_trip()
    {
        Assert.Equal("9F04", CcTest.Hex(new Security2KexGet()));
        var report = CcTest.Parse<Security2KexReport>("9F0500020183");
        Assert.Equal([1], report.SupportedKexSchemes);
        Assert.Equal([0], report.SupportedEcdhProfiles);
        Assert.Contains(SecurityClass.S2Unauthenticated, report.RequestedKeys);
        Assert.Contains(SecurityClass.S2Authenticated, report.RequestedKeys);
        Assert.Contains(SecurityClass.S0Legacy, report.RequestedKeys);

        var set = new Security2KexSet(false, false, 1, 0, [SecurityClass.S2Unauthenticated]);
        Assert.Equal("9F0600020101", CcTest.Hex(set));
        // Only the echo is answered, with the echoed KEX Report or KEX Fail (zwave-js getExpectedResponseForKEXSet).
        Assert.False(set.ExpectsReport);
        Assert.False(set.IsExpectedReport(CcTest.Parse<Security2KexReport>("9F0501020101")));
        var echo = new Security2KexSet(false, true, 1, 0, [SecurityClass.S2Unauthenticated]);
        Assert.True(echo.ExpectsReport);
        Assert.True(echo.IsExpectedReport(CcTest.Parse<Security2KexReport>("9F0501020101")));
        Assert.False(echo.IsExpectedReport(CcTest.Parse<Security2KexReport>("9F0500020101")));
        Assert.True(echo.IsExpectedReport(CcTest.Parse<Security2KexFail>("9F0707")));

        Assert.Equal("9F0901", CcTest.Hex(new Security2NetworkKeyGet(SecurityClass.S2Unauthenticated)));
        var nk = CcTest.Parse<Security2NetworkKeyReport>("9F0A04" + Convert.ToHexString(Key));
        Assert.Equal(SecurityClass.S2AccessControl, nk.GrantedKey);
        Assert.Equal("9F0C02", CcTest.Hex(new Security2TransferEnd(true, false)));
        var pk = CcTest.Parse<Security2PublicKeyReport>("9F0801" + new string('A', 64));
        Assert.True(pk.IncludingNode);
        Assert.Equal(32, pk.PublicKey.Length);
        Assert.Equal([CommandClasses.BinarySwitch], CcTest.Parse<Security2CommandsSupportedReport>("9F0E25").SupportedCommandClasses);
    }

    [Fact]
    public void S2_unknown_critical_extension_discards_the_command()
    {
        var device = new Party(2, SecurityClass.S2Unauthenticated);
        // Sequence 5, unencrypted extensions; extension length 2, critical, type 0x3F; then 8 tag bytes.
        byte[] frame = [0x9F, 0x03, 0x05, 0x01, 0x02, 0x7F, .. new byte[8]];
        var result = Assert.IsType<UnknownCommand>(device.Receive(frame, 1));
        Assert.Equal(Security2DecodeError.InvalidExtension, Assert.IsType<Security2DecodeException>(result.Error).Error);
    }

    // ── S0 ──────────────────────────────────────────────────────────────────

    [Fact]
    public void S0_encapsulation_round_trip()
    {
        var a = new SecurityManagerS0(Key, 1, TimeSpan.FromSeconds(5));
        var b = new SecurityManagerS0(Key, 2, TimeSpan.FromSeconds(5));
        var ctxA = new CcContext { OwnNodeId = 1, SecurityManagerS0 = a, GetSupportedVersion = (_, _, _) => 1 };
        var ctxB = new CcContext { OwnNodeId = 2, SecurityManagerS0 = b, GetSupportedVersion = (_, _, _) => 1 };

        // B hands out a nonce, A encrypts with it.
        var nonce = b.GenerateNonce(1)!;
        var reportBytes = new SecurityNonceReport(nonce) { NodeId = 1 }.Serialize(ctxB);
        var report = Assert.IsType<SecurityNonceReport>(CcRegistry.Parse(reportBytes, 2, ctxA));
        a.StoreNonceFrom(2, report.Nonce);

        var encap = new SecurityCommandEncapsulation(new BinarySwitchSet(true)) { NodeId = 2 };
        var bytes = encap.Serialize(ctxA);
        Assert.Equal(0x81, bytes[1]);

        var received = Assert.IsType<SecurityCommandEncapsulation>(CcRegistry.Parse(bytes, 1, ctxB));
        var inner = Assert.IsType<BinarySwitchSet>(received.Encapsulated);
        Assert.True(inner.TargetValue);
        Assert.Equal(SecurityClass.S0Legacy, inner.SecurityClass);

        // The nonce is used once.
        Assert.IsType<UnknownCommand>(CcRegistry.Parse(bytes, 1, ctxB));
    }

    [Fact]
    public void S0_tampered_frame_is_rejected()
    {
        var a = new SecurityManagerS0(Key, 1, TimeSpan.FromSeconds(5));
        var b = new SecurityManagerS0(Key, 2, TimeSpan.FromSeconds(5));
        var ctxA = new CcContext { OwnNodeId = 1, SecurityManagerS0 = a };
        var ctxB = new CcContext { OwnNodeId = 2, SecurityManagerS0 = b };
        var nonce = b.GenerateNonce(1)!;
        var bytes = new SecurityCommandEncapsulation(new BinarySwitchGet(), nonce) { NodeId = 2 }.Serialize(ctxA);
        bytes[12] ^= 0x01;
        var result = Assert.IsType<UnknownCommand>(CcRegistry.Parse(bytes, 1, ctxB));
        Assert.Contains("auth code", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void S0_simple_commands()
    {
        Assert.Equal("9840", CcTest.Hex(new SecurityNonceGet()));
        Assert.Equal("980400", CcTest.Hex(new SecuritySchemeGet()));
        CcTest.Parse<SecuritySchemeReport>("980500");
        Assert.Equal("9806" + Convert.ToHexString(Key), CcTest.Hex(new SecurityNetworkKeySet(Key)));
        var supported = CcTest.Parse<SecurityCommandsSupportedReport>("980300252620EF2B");
        Assert.Equal(0, supported.ReportsToFollow);
        Assert.Equal([CommandClasses.BinarySwitch, CommandClasses.MultilevelSwitch, CommandClasses.Basic], supported.CommandClasses.Supported);
        Assert.Equal([CommandClasses.SceneActivation], supported.CommandClasses.Controlled);
    }
}
