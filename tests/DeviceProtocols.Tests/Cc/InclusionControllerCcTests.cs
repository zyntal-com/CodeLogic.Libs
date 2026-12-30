using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// zwave-js has no InclusionControllerCC.test.ts; the vectors follow the payload layout of
// packages/cc/src/cc/InclusionControllerCC.ts (Initiate: node ID, step; Complete: step, status).
public class InclusionControllerCcTests
{
    [Fact]
    public void Initiate_round_trips()
    {
        Assert.Equal("74010C01", CcTest.Hex(new InclusionControllerInitiate(12, InclusionControllerStep.ProxyInclusion)));
        Assert.Equal("74010703", CcTest.Hex(new InclusionControllerInitiate(7, InclusionControllerStep.ProxyInclusionReplace)));

        var initiate = CcTest.Parse<InclusionControllerInitiate>("74010C02");
        Assert.Equal(12, initiate.IncludedNodeId);
        Assert.Equal(InclusionControllerStep.S0Inclusion, initiate.Step);
    }

    [Fact]
    public void Complete_round_trips()
    {
        Assert.Equal("74020101", CcTest.Hex(new InclusionControllerComplete(InclusionControllerStep.ProxyInclusion, InclusionControllerStatus.Ok)));

        var complete = CcTest.Parse<InclusionControllerComplete>("74020203");
        Assert.Equal(InclusionControllerStep.S0Inclusion, complete.Step);
        Assert.Equal(InclusionControllerStatus.Failed, complete.Status);

        // The status is not validated (as in zwave-js).
        Assert.Equal((InclusionControllerStatus)0x7F, CcTest.Parse<InclusionControllerComplete>("7402037F").Status);
    }

    [Fact]
    public void Invalid_steps_and_short_payloads_are_rejected()
    {
        Assert.NotNull(CcTest.Parse<UnknownCommand>("74010C04").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("74010C00").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("74020501").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("74010C").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("7402").Reason);
    }

    [Fact]
    public void Unsupported_command_is_unknown() => CcTest.Parse<UnknownCommand>("74FF");

    [Fact]
    public void Is_registered_without_interview_or_values()
    {
        var def = CcRegistry.Get(CommandClasses.InclusionController)!;
        Assert.Equal(1, def.ImplementedVersion);
        Assert.Null(def.Interviewer);
        Assert.Null(def.SetValue);
    }
}
