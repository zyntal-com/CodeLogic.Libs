using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/PowerlevelCC.ts (implemented version 1).

/// <summary>Transmit power levels.</summary>
public enum Powerlevel : byte
{
    /// <summary>Normal power.</summary>
    NormalPower = 0x00,
    /// <summary>-1 dBm.</summary>
    Minus1dBm = 0x01,
    /// <summary>-2 dBm.</summary>
    Minus2dBm = 0x02,
    /// <summary>-3 dBm.</summary>
    Minus3dBm = 0x03,
    /// <summary>-4 dBm.</summary>
    Minus4dBm = 0x04,
    /// <summary>-5 dBm.</summary>
    Minus5dBm = 0x05,
    /// <summary>-6 dBm.</summary>
    Minus6dBm = 0x06,
    /// <summary>-7 dBm.</summary>
    Minus7dBm = 0x07,
    /// <summary>-8 dBm.</summary>
    Minus8dBm = 0x08,
    /// <summary>-9 dBm.</summary>
    Minus9dBm = 0x09,
}

/// <summary>Status of a powerlevel test.</summary>
public enum PowerlevelTestStatus : byte
{
    /// <summary>Failed.</summary>
    Failed = 0x00,
    /// <summary>Success.</summary>
    Success = 0x01,
    /// <summary>In progress.</summary>
    InProgress = 0x02,
}

/// <summary>Powerlevel CC (0x73): temporarily lowers transmit power and runs link tests. No interview, no values.</summary>
public static class PowerlevelCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Test Node Set.</summary>
    public const byte TestNodeSet = 0x04;
    /// <summary>Test Node Get.</summary>
    public const byte TestNodeGet = 0x05;
    /// <summary>Test Node Report.</summary>
    public const byte TestNodeReport = 0x06;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Powerlevel, 1, new Dictionary<byte, CcParser>
    {
        [Set] = (f, _) =>
        {
            var (level, timeout) = ParseLevel(f);
            return new PowerlevelSet(level, timeout);
        },
        [Get] = (_, _) => new PowerlevelGet(),
        [Report] = (f, _) =>
        {
            var (level, timeout) = ParseLevel(f);
            return new PowerlevelReport(level, timeout);
        },
        [TestNodeSet] = PowerlevelTestNodeSet.Parse,
        [TestNodeGet] = (_, _) => new PowerlevelTestNodeGet(),
        [TestNodeReport] = PowerlevelTestNodeReport.Parse,
    });

    // The timeout only applies to reduced power levels.
    private static (Powerlevel Level, byte? Timeout) ParseLevel(CcFrame frame)
    {
        var r = frame.Reader();
        var level = (Powerlevel)r.ReadByte();
        return level == Powerlevel.NormalPower ? (level, null) : (level, r.ReadByte());
    }
}

/// <summary>Sets the transmit power for a while.</summary>
public sealed class PowerlevelSet : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="powerlevel">The level.</param>
    /// <param name="timeout">For how long in seconds (1–255); required for reduced levels, ignored for normal power.</param>
    public PowerlevelSet(Powerlevel powerlevel, byte? timeout = null)
    {
        Powerlevel = powerlevel;
        if (powerlevel != Powerlevel.NormalPower)
        {
            if (timeout is null or < 1) throw new ArgumentException("The timeout parameter must be between 1 and 255.", nameof(timeout));
            Timeout = timeout;
        }
    }

    /// <summary>The level.</summary>
    public Powerlevel Powerlevel { get; }

    /// <summary>Timeout in seconds (null for normal power).</summary>
    public byte? Timeout { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Powerlevel;

    /// <inheritdoc/>
    public override byte Command => PowerlevelCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)Powerlevel).Byte(Timeout ?? 0);
}

/// <summary>Asks for the transmit power.</summary>
public sealed class PowerlevelGet : CcGet<PowerlevelReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Powerlevel;

    /// <inheritdoc/>
    public override byte Command => PowerlevelCc.Get;
}

/// <summary>The transmit power.</summary>
/// <param name="powerlevel">The level.</param>
/// <param name="timeout">Remaining seconds (null for normal power).</param>
public sealed class PowerlevelReport(Powerlevel powerlevel, byte? timeout = null) : CommandClass
{
    /// <summary>The level.</summary>
    public Powerlevel Powerlevel => powerlevel;

    /// <summary>Remaining seconds.</summary>
    public byte? Timeout => timeout;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Powerlevel;

    /// <inheritdoc/>
    public override byte Command => PowerlevelCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)powerlevel).Byte(timeout ?? 0);
}

/// <summary>Tells the node to send test frames to another node.</summary>
/// <param name="testNodeId">The node to test the link to.</param>
/// <param name="powerlevel">The level to send with.</param>
/// <param name="testFrameCount">How many frames.</param>
public sealed class PowerlevelTestNodeSet(byte testNodeId, Powerlevel powerlevel, ushort testFrameCount) : CommandClass
{
    /// <summary>Test node.</summary>
    public byte TestNodeId => testNodeId;

    /// <summary>Level.</summary>
    public Powerlevel Powerlevel => powerlevel;

    /// <summary>Frame count.</summary>
    public ushort TestFrameCount => testFrameCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Powerlevel;

    /// <inheritdoc/>
    public override byte Command => PowerlevelCc.TestNodeSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(testNodeId).Byte((byte)powerlevel).UInt16(testFrameCount);

    internal static PowerlevelTestNodeSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new PowerlevelTestNodeSet(r.ReadByte(), (Powerlevel)r.ReadByte(), r.ReadUInt16());
    }
}

/// <summary>Asks for the result of a link test.</summary>
public sealed class PowerlevelTestNodeGet : CcGet<PowerlevelTestNodeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Powerlevel;

    /// <inheritdoc/>
    public override byte Command => PowerlevelCc.TestNodeGet;
}

/// <summary>The result of a link test.</summary>
/// <param name="testNodeId">The tested node.</param>
/// <param name="status">Status.</param>
/// <param name="acknowledgedFrames">Frames acknowledged so far.</param>
public sealed class PowerlevelTestNodeReport(byte testNodeId, PowerlevelTestStatus status, ushort acknowledgedFrames) : CommandClass
{
    /// <summary>Test node.</summary>
    public byte TestNodeId => testNodeId;

    /// <summary>Status.</summary>
    public PowerlevelTestStatus Status => status;

    /// <summary>Acknowledged frames.</summary>
    public ushort AcknowledgedFrames => acknowledgedFrames;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Powerlevel;

    /// <inheritdoc/>
    public override byte Command => PowerlevelCc.TestNodeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(testNodeId).Byte((byte)status).UInt16(acknowledgedFrames);

    internal static PowerlevelTestNodeReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var node = r.ReadByte();
        var status = r.ReadByte();
        if (status > (byte)PowerlevelTestStatus.InProgress) throw new ArgumentException($"Invalid test status {status}.");
        return new PowerlevelTestNodeReport(node, (PowerlevelTestStatus)status, r.ReadUInt16());
    }
}
