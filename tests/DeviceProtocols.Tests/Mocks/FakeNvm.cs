using System.Buffers.Binary;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>
/// An in-memory controller NVM for <see cref="FakeController"/>: answers the 500-series ExtNVM commands, the
/// 700-series (Extended)NVMOperations, FirmwareUpdateNVM, SetRFReceiveMode, SoftReset and GetControllerId.
/// Attach with <see cref="Attach"/>. Every handled command is logged in <see cref="Log"/>.
/// </summary>
internal sealed class FakeNvm
{
    private readonly Lock _gate = new();
    private bool _open;

    public FakeNvm(byte[] data) => Data = data;

    /// <summary>The NVM content.</summary>
    public byte[] Data { get; }

    /// <summary>Size code GetNVMId reports (500 series).</summary>
    public NvmSize SizeCode { get; set; } = NvmSize.Size16KB;

    /// <summary>Largest chunk a read returns (a response frame cannot carry 255 data bytes anyway).</summary>
    public int MaxReadChunk { get; set; } = 200;

    /// <summary>Reads asking for more than this return no data (some SDKs do that).</summary>
    public int? EmptyAbove { get; set; }

    /// <summary>Status the Open sub-command answers with.</summary>
    public NvmOperationStatus OpenStatus { get; set; } = NvmOperationStatus.Ok;

    /// <summary>A read that covers this offset fails with <see cref="ReadErrorStatus"/>.</summary>
    public int? ReadErrorAt { get; set; }

    /// <summary>Status of the failing read.</summary>
    public NvmOperationStatus ReadErrorStatus { get; set; } = NvmOperationStatus.Error;

    /// <summary>Whether FirmwareUpdateNVM Init reports support.</summary>
    public bool OtwSupported { get; set; } = true;

    /// <summary>Whether the image CRC check passes.</summary>
    public bool OtwCrcValid { get; set; } = true;

    /// <summary>The firmware update region.</summary>
    public byte[] OtwRegion { get; } = new byte[64 * 1024];

    /// <summary>The NEWIMAGE marker.</summary>
    public bool NewImage { get; private set; }

    /// <summary>Home ID / own node ID reported after a restart.</summary>
    public (uint HomeId, byte NodeId) ControllerId { get; set; } = (0xC0FFEE01, 1);

    /// <summary>Handled commands, in order ("RF off", "Open", "Read 0+255", "Write 0+100", "Close", "SoftReset", ...).</summary>
    public RecordedList<string> Log { get; } = [];

    /// <summary>Lengths requested by read commands.</summary>
    public RecordedList<int> ReadLengths { get; } = [];

    public bool IsOpen
    {
        get { lock (_gate) return _open; }
    }

    /// <summary>Delay before each answer.</summary>
    public TimeSpan Delay { get; set; }

    public void Attach(FakeController fake) => fake.OnRequest = async (msg, c) =>
    {
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay);
        Handle(msg, c);
    };

    private void Add(string entry)
    {
        lock (_gate) Log.Add(entry);
    }

    private void Handle(SerialMessage msg, FakeController c)
    {
        var p = msg.Payload.Span;
        switch (msg.Function)
        {
            case FunctionType.SetRFReceiveMode:
                Add(p[0] != 0 ? "RF on" : "RF off");
                c.SendResponse(msg.Function, 0x01);
                break;
            case FunctionType.SoftReset:
                Add("SoftReset");
                lock (_gate) _open = false;
                c.SendRequest(FunctionType.SerialApiStarted, Convert.FromHexString("0700010207025E9F01"));
                break;
            case FunctionType.GetControllerId:
                Add("GetControllerId");
                c.SendResponse(msg.Function, [.. BitConverterBe(ControllerId.HomeId), ControllerId.NodeId]);
                break;

            // ── 500 series ──
            case FunctionType.GetNvmId:
                Add("GetNvmId");
                c.SendResponse(msg.Function, 0x00, 0xEF, (byte)NvmType.Flash, (byte)SizeCode);
                break;
            case FunctionType.ExtNvmReadLongBuffer:
            {
                var offset = Be24(p);
                var length = BinaryPrimitives.ReadUInt16BigEndian(p[3..]);
                Add($"Read {offset}+{length}");
                lock (_gate) ReadLengths.Add(length);
                c.SendResponse(msg.Function, ReadData(offset, length));
                break;
            }
            case FunctionType.ExtNvmWriteLongBuffer:
            {
                var offset = Be24(p);
                var length = BinaryPrimitives.ReadUInt16BigEndian(p[3..]);
                Add($"Write {offset}+{length}");
                p.Slice(5, length).CopyTo(Data.AsSpan(offset));
                c.SendResponse(msg.Function, 0x01);
                break;
            }
            case FunctionType.ExtNvmReadLongByte:
                c.SendResponse(msg.Function, Data[Be24(p)]);
                break;
            case FunctionType.ExtNvmWriteLongByte:
                Data[Be24(p)] = p[3];
                c.SendResponse(msg.Function, 0x01);
                break;

            // ── 700 series ──
            case FunctionType.NvmOperations:
                HandleOperations(msg, c, extended: false);
                break;
            case FunctionType.ExtendedNvmOperations:
                HandleOperations(msg, c, extended: true);
                break;

            // ── 500-series OTW ──
            case FunctionType.FirmwareUpdateNvm:
                HandleOtw(msg, c);
                break;
        }
    }

    private void HandleOperations(SerialMessage msg, FakeController c, bool extended)
    {
        var p = msg.Payload.Span;
        var command = (NvmOperationsCommand)p[0];
        var offsetSize = extended ? 4 : 2;
        switch (command)
        {
            case NvmOperationsCommand.Open:
                Add("Open");
                if (OpenStatus == NvmOperationStatus.Ok)
                {
                    lock (_gate) _open = true;
                    Reply((byte)OpenStatus, (uint)Data.Length, extended ? [0x0F] : []);
                }
                else
                {
                    Reply((byte)OpenStatus, 0, []);
                }
                break;
            case NvmOperationsCommand.Close:
                Add("Close");
                lock (_gate) _open = false;
                Reply(0, 0, []);
                break;
            case NvmOperationsCommand.Read:
            {
                int length = p[1];
                var offset = (int)(extended ? BinaryPrimitives.ReadUInt32BigEndian(p[2..]) : BinaryPrimitives.ReadUInt16BigEndian(p[2..]));
                Add($"Read {offset}+{length}");
                lock (_gate) ReadLengths.Add(length);
                if (!IsOpen)
                {
                    Reply((byte)NvmOperationStatus.OperationMismatch, (uint)offset, []);
                    break;
                }
                if (ReadErrorAt is { } bad && bad >= offset && bad < offset + length)
                {
                    Reply((byte)ReadErrorStatus, (uint)offset, []);
                    break;
                }
                var data = ReadData(offset, length);
                var eof = offset + data.Length >= Data.Length;
                Reply(eof ? (byte)NvmOperationStatus.EndOfFile : (byte)0, (uint)offset, data);
                break;
            }
            case NvmOperationsCommand.Write:
            {
                int length = p[1];
                var offset = (int)(extended ? BinaryPrimitives.ReadUInt32BigEndian(p[2..]) : BinaryPrimitives.ReadUInt16BigEndian(p[2..]));
                Add($"Write {offset}+{length}");
                if (!IsOpen)
                {
                    Reply((byte)NvmOperationStatus.OperationMismatch, (uint)offset, []);
                    break;
                }
                p.Slice(1 + 1 + offsetSize, length).CopyTo(Data.AsSpan(offset));
                var eof = offset + length >= Data.Length;
                Reply(eof ? (byte)NvmOperationStatus.EndOfFile : (byte)0, (uint)offset, []);
                break;
            }
        }

        void Reply(byte status, uint offsetOrSize, byte[] data)
        {
            byte[] header = extended
                ? [status, (byte)data.Length, (byte)(offsetOrSize >> 24), (byte)(offsetOrSize >> 16), (byte)(offsetOrSize >> 8), (byte)offsetOrSize]
                : [status, (byte)data.Length, (byte)(offsetOrSize >> 8), (byte)offsetOrSize];
            c.SendResponse(msg.Function, [.. header, .. data]);
        }
    }

    private void HandleOtw(SerialMessage msg, FakeController c)
    {
        var p = msg.Payload.Span;
        var command = (FirmwareUpdateNvmCommand)p[0];
        Add($"OTW {command}");
        switch (command)
        {
            case FirmwareUpdateNvmCommand.Init:
                c.SendResponse(msg.Function, (byte)command, OtwSupported ? (byte)1 : (byte)0);
                break;
            case FirmwareUpdateNvmCommand.Write:
            {
                var offset = Be24(p[1..]);
                var length = BinaryPrimitives.ReadUInt16BigEndian(p[4..]);
                p.Slice(6, length).CopyTo(OtwRegion.AsSpan(offset));
                c.SendResponse(msg.Function, (byte)command, 0x00);
                break;
            }
            case FirmwareUpdateNvmCommand.IsValidCrc16:
                c.SendResponse(msg.Function, (byte)command, OtwCrcValid ? (byte)1 : (byte)0, 0x12, 0x34);
                break;
            case FirmwareUpdateNvmCommand.SetNewImage:
                NewImage = p[1] != 0;
                c.SendResponse(msg.Function, (byte)command, 0x01);
                break;
            case FirmwareUpdateNvmCommand.GetNewImage:
                c.SendResponse(msg.Function, (byte)command, NewImage ? (byte)1 : (byte)0);
                break;
            case FirmwareUpdateNvmCommand.UpdateCrc16:
                c.SendResponse(msg.Function, (byte)command, 0xAB, 0xCD);
                break;
        }
    }

    private byte[] ReadData(int offset, int length)
    {
        if (EmptyAbove is { } limit && length > limit) return [];
        var n = Math.Max(0, Math.Min(Math.Min(length, MaxReadChunk), Data.Length - offset));
        return Data.AsSpan(offset, n).ToArray();
    }

    private static int Be24(ReadOnlySpan<byte> p) => (p[0] << 16) | (p[1] << 8) | p[2];

    private static byte[] BitConverterBe(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }
}
