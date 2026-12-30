using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Catalog.Tuya;

/// <summary>What only products of Tuya need to say, in addition to <see cref="ZigbeePart"/>.</summary>
public class TuyaPart : ZigbeePart
{
    /// <summary>Whether its clock counts from 1970, and not from 2000.</summary>
    public bool TimeFrom1970 { get; init; }

    /// <summary>Whether it has to be asked for its values after it was switched on.</summary>
    public bool QueryWhenAnnounced { get; init; }
}

/// <summary>What all devices with a chip of Tuya do in their own way. They are sold under hundreds of brands.</summary>
/// <remarks>Ported from zigbee-herdsman-converters <c>lib/tuya.ts</c> and zigbee-herdsman <c>controller/model/device.ts</c>.</remarks>
public sealed partial class TuyaManufacturer : ZigbeeManufacturer
{
    private const ushort Code = 4619, OtherCode = 4098, Basic = 0x0000, OnOff = 0x0006;
    private const byte Data = 0x00, Query = 0x03, Time = 0x24, Connection = 0x25;
    private static int _sequence;

    internal static readonly ZclCommand SetData = new(Data, "dataRequest", new ZclParameter("data", ZclType.Rest));
    private static readonly ZclCommand QueryData = new(Query, "dataQuery");

    internal static ushort NextSequence() => (ushort)Interlocked.Increment(ref _sequence);

    /// <inheritdoc/>
    public override bool Includes(ZigbeeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ManufacturerCode is Code or OtherCode || node.EndpointWith(TuyaDatapoint.Cluster) is not null || node.Product.Manufacturer is { } name && (Name().IsMatch(name) || name == "HOBEIAN") || node.Part is TuyaPart;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<ZclCluster> Clusters { get; } = [new(TuyaDatapoint.Cluster, "tuya") { Commands = [SetData, QueryData] }];

    /// <inheritdoc/>
    public override async Task BeforeReadingAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(node);
        // End devices leave again when they are asked too early; others sleep so soon that the names must come first.
        if (node.ManufacturerCode == Code && node.Kind == NodeKind.EndDevice && !node.IsReady) await driver.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        else if (node.ManufacturerCode == OtherCode && node.Product.Model is null) await driver.ReadAsync(node, 1, Basic, [0x0005, 0x0004], ZigbeeSendOptions.Now, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Many of them never finish, and need nothing more than their names to work.</remarks>
    public override ZigbeeProduct? Accept(ZigbeeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Product is { Model: { } model, Manufacturer: { } maker } p && (maker == "HOBEIAN" || (Model().IsMatch(model) && Name().IsMatch(maker))) ? p with { PowerSource = p.PowerSource ?? 3 } : null;
    }

    /// <inheritdoc/>
    public override async Task<Result> ConfigureAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(node);
        // Without this question, exactly as Tuya's own gateway asks it, some devices only do half of what they can.
        var asked = await driver.ReadAsync(node, node.Endpoints.FirstOrDefault()?.Id ?? 1, Basic, [0x0004, 0x0000, 0x0001, 0x0005, 0x0007, 0xFFFE], ZigbeeSendOptions.Now, cancellationToken).ConfigureAwait(false);
        return asked.IsFailure ? asked.Error! : Result.Success();
    }

    /// <inheritdoc/>
    public override Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.EndpointWith(TuyaDatapoint.Cluster) is null ? Task.FromResult(Result.Success()) : QueryAsync(driver, node, cancellationToken);
    }

    /// <summary>Asks a device to tell all of its data points.</summary>
    internal static async Task<Result> QueryAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken ct)
    {
        var r = await driver.CommandAsync(node, TuyaDatapoint.EndpointOf(node), TuyaDatapoint.Cluster, QueryData, null, new ZigbeeSendOptions { NoAnswer = true, Replaces = "query" }, ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <inheritdoc/>
    public override bool RefreshesWhenAnnounced(ZigbeeNode node) => node?.Part is TuyaPart { QueryWhenAnnounced: true };

    /// <inheritdoc/>
    public override void OnCommand(ZigbeeDriver driver, ZigbeeCommand command)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(command);
        if (command.Cluster != TuyaDatapoint.Cluster) return;
        switch (command.Header.Command)
        {
            // Answers, reports and what it tells by itself all look the same.
            case 0x01 or 0x02 or 0x05 or 0x06 or 0x0A when command.Payload.Length > 2:
                driver.Note(command.Node, Read(command.Payload).Select(p => (new ValueKey(command.Endpoint, TuyaDatapoint.Cluster, p.Id), p.Value)), true);
                break;
            case Time:
                var local = driver.LocalNow;
                var from = command.Node.Part is TuyaPart { TimeFrom1970: true } ? DateTimeOffset.UnixEpoch : new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                var utc = (long)(local - from).TotalSeconds;
                _ = driver.AnswerAsync(command, Time, new ZigbeeWriter().UInt16(8).UIntBigEndian((ulong)utc, 4).UIntBigEndian((ulong)(utc + (long)local.Offset.TotalSeconds), 4).ToArray(), sameSequence: false);
                break;
            case Connection when command.Payload.Length >= 2:
                // Yes, there is a gateway, and it is connected. The device repeats the question until it hears that, and wants its number back.
                _ = driver.AnswerAsync(command, Connection, [command.Payload[0], command.Payload[1], 1], sameSequence: false);
                break;
        }
    }

    private static List<(byte Id, object? Value)> Read(byte[] payload)
    {
        var reader = new ZigbeeReader(payload);
        reader.Skip(2); // a number that counts up
        List<(byte, object?)> all = [];
        // Some send one that is cut off at the end: the others count.
        while (reader.Remaining >= 4)
        {
            var (id, type, length) = (reader.ReadByte(), (TuyaType)reader.ReadByte(), (int)reader.ReadUIntBigEndian(2));
            if (length > reader.Remaining) break;
            all.Add((id, TuyaDatapoint.FromBytes(type, reader.ReadBytes(length))));
        }
        return all;
    }

    /// <inheritdoc/>
    /// <remarks>The models that start with TS004 have a button for each endpoint.</remarks>
    public override IReadOnlyList<DeviceButton> ButtonsOf(ZigbeeNode node, IReadOnlyList<DeviceButton> usual) => node?.Product.Model?.StartsWith("TS004", StringComparison.Ordinal) != true ? usual
        : [.. node.Endpoints.Select(e => new DeviceButton(e.Id, node.Endpoints.Count > 1 ? $"Button {e.Id}" : "Button"))];

    /// <inheritdoc/>
    public override (int Button, ButtonAction Action, int Presses)? ButtonOf(ZigbeeCommand command) =>
        command is not { Cluster: OnOff, Header: { IsGeneral: false, Command: 0xFD }, Payload: [var how, ..] } ? null
        : how switch { 0 => (command.Endpoint, ButtonAction.Pressed, 1), 1 => (command.Endpoint, ButtonAction.Pressed, 2), 2 => (command.Endpoint, ButtonAction.Held, 0), _ => null };

    [GeneratedRegex(@"^TS\d*[A-Z]?$")] private static partial Regex Model();
    [GeneratedRegex("^_T[A-Z0-9]+_")] private static partial Regex Name();
}
