using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters;

/// <summary>
/// Everything that makes a coordinator what it is: with it, another stick can take its place, also one of another maker, and no device has to be added again.
/// </summary>
/// <remarks>
/// As a file it has the open format <a href="https://github.com/zigpy/open-coordinator-backup">open-coordinator-backup</a>, which Zigbee2MQTT and Home Assistant
/// write too. It has the network key, so it is a secret.
/// </remarks>
public sealed record CoordinatorBackup
{
    /// <summary>The address of the coordinator.</summary>
    public required IeeeAddress Coordinator { get; init; }

    /// <summary>The short number of the network.</summary>
    public required ushort PanId { get; init; }

    /// <summary>The long number of the network.</summary>
    public required IeeeAddress ExtendedPanId { get; init; }

    /// <summary>The channel, 11 to 26.</summary>
    public required int Channel { get; init; }

    /// <summary>The key of the network, 16 bytes.</summary>
    public required byte[] NetworkKey { get; init; }

    /// <summary>The number of the network key.</summary>
    public byte KeySequence { get; init; }

    /// <summary>How many frames were sent with the key. Devices ignore a coordinator that starts again from a lower one.</summary>
    public uint FrameCounter { get; init; }

    /// <summary>The security level, 5 for every usual network.</summary>
    public byte SecurityLevel { get; init; } = 5;

    /// <summary>Goes up with every change of the channel.</summary>
    public byte UpdateId { get; init; }

    /// <summary>What the keys between the coordinator and each device are made from on a Texas Instruments stick, 16 bytes, or null.</summary>
    public byte[]? ZStackLinkKeySeed { get; init; }

    /// <summary>What they are made from on a Silicon Labs stick, 16 bytes, or null.</summary>
    public byte[]? EmberHashedLinkKey { get; init; }

    /// <summary>The devices that the stick knows, those with a key of their own at least.</summary>
    public IReadOnlyList<BackupDevice> Devices { get; init; } = [];

    /// <summary>Whether another one is of the same network.</summary>
    public bool IsSameNetwork(CoordinatorBackup other) => other is not null && PanId == other.PanId && ExtendedPanId == other.ExtendedPanId && NetworkKey.AsSpan().SequenceEqual(other.NetworkKey);

    /// <summary>Without the keys, so that it can be logged.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"network 0x{PanId:X4} ({ExtendedPanId}) on channel {Channel}");

    // ── As a file ───────────────────────────────────────────────────────────

    /// <summary>As JSON in the open format.</summary>
    /// <param name="source">What wrote it.</param>
    /// <param name="at">When.</param>
    public JsonObject ToJson(string source, DateTimeOffset at) => new()
    {
        ["metadata"] = new JsonObject
        {
            ["format"] = Format, ["version"] = 1, ["source"] = source, ["internal"] = new JsonObject { ["date"] = at.ToString("O", CultureInfo.InvariantCulture) },
        },
        ["stack_specific"] = Specific(),
        ["coordinator_ieee"] = Hex(Coordinator),
        ["pan_id"] = PanId.ToString("x4", CultureInfo.InvariantCulture),
        ["extended_pan_id"] = Hex(ExtendedPanId),
        ["nwk_update_id"] = UpdateId,
        ["security_level"] = SecurityLevel,
        ["channel"] = Channel,
        ["channel_mask"] = new JsonArray(Channel),
        ["network_key"] = new JsonObject { ["key"] = Hex(NetworkKey), ["sequence_number"] = KeySequence, ["frame_counter"] = FrameCounter },
        ["devices"] = new JsonArray([.. Devices.Select(d =>
        {
            var o = new JsonObject { ["nwk_address"] = d.NetworkAddress?.ToString("x4", CultureInfo.InvariantCulture), ["ieee_address"] = Hex(d.Address), ["is_child"] = d.IsChild };
            if (d.LinkKey is { } key) o["link_key"] = new JsonObject { ["key"] = Hex(key), ["rx_counter"] = d.ReceiveCounter, ["tx_counter"] = d.SendCounter };
            return (JsonNode)o;
        })]),
    };

    private const string Format = "zigpy/open-coordinator-backup";

    private JsonObject Specific()
    {
        JsonObject all = [];
        if (ZStackLinkKeySeed is { } seed) all["zstack"] = new JsonObject { ["tclk_seed"] = Hex(seed) };
        if (EmberHashedLinkKey is { } hashed) all["ezsp"] = new JsonObject { ["hashed_tclk"] = Hex(hashed) };
        return all;
    }

    /// <summary>Reads the open format, whichever program wrote it.</summary>
    /// <param name="text">The JSON.</param>
    public static Result<CoordinatorBackup> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var root = JsonNode.Parse(text) as JsonObject ?? throw new FormatException("It is no JSON object.");
            if ((string?)root["metadata"]?["format"] != Format) throw new FormatException("It is no coordinator backup in the open format.");
            var key = root["network_key"] ?? throw new FormatException("The network key is missing.");
            var channel = (int?)root["channel"] ?? 0;
            if (channel is < ZigbeeIds.FirstChannel or > ZigbeeIds.LastChannel) throw new FormatException($"The channel {channel} does not exist.");
            return new CoordinatorBackup
            {
                Coordinator = Address(root["coordinator_ieee"]), PanId = Short(root["pan_id"]) ?? throw new FormatException("The PAN ID is missing."),
                ExtendedPanId = Address(root["extended_pan_id"]), Channel = channel, NetworkKey = Key(key["key"]) ?? throw new FormatException("The network key is missing."),
                KeySequence = (byte?)key["sequence_number"] ?? 0, FrameCounter = (uint?)key["frame_counter"] ?? 0, SecurityLevel = (byte?)root["security_level"] ?? 5, UpdateId = (byte?)root["nwk_update_id"] ?? 0,
                ZStackLinkKeySeed = Key(root["stack_specific"]?["zstack"]?["tclk_seed"]), EmberHashedLinkKey = Key(root["stack_specific"]?["ezsp"]?["hashed_tclk"]),
                Devices = [.. (root["devices"] as JsonArray ?? []).OfType<JsonObject>().Select(d => new BackupDevice(Address(d["ieee_address"]))
                {
                    NetworkAddress = Short(d["nwk_address"]), IsChild = (bool?)d["is_child"] ?? true, LinkKey = Key(d["link_key"]?["key"]),
                    ReceiveCounter = (uint?)d["link_key"]?["rx_counter"] ?? 0, SendCounter = (uint?)d["link_key"]?["tx_counter"] ?? 0,
                })],
            };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return Error.Validation(DeviceProtocolsErrors.FileInvalid, $"The backup of the coordinator cannot be read: {ex.Message}");
        }
    }

    private static string Hex(IeeeAddress a) => a.Value.ToString("x16", CultureInfo.InvariantCulture);
    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
    private static IeeeAddress Address(JsonNode? node) => IeeeAddress.Parse((string?)node ?? "");
    private static ushort? Short(JsonNode? node) => (string?)node is { Length: > 0 } s ? ushort.Parse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) : null;

    private static byte[]? Key(JsonNode? node) => (string?)node is not { Length: > 0 } s ? null
        : Convert.FromHexString(s) is { Length: 16 } key ? key : throw new FormatException("A key must have 16 bytes.");
}

/// <summary>A device in a <see cref="CoordinatorBackup"/>.</summary>
/// <param name="Address">Its address.</param>
public sealed record BackupDevice(IeeeAddress Address)
{
    /// <summary>Its short address, or null when it is not known.</summary>
    public ushort? NetworkAddress { get; init; }

    /// <summary>Whether it is connected to the coordinator directly, without another device between them.</summary>
    public bool IsChild { get; init; }

    /// <summary>The key that only it and the coordinator have, 16 bytes, or null.</summary>
    public byte[]? LinkKey { get; init; }

    /// <summary>The frame counter of the last frame from it.</summary>
    public uint ReceiveCounter { get; init; }

    /// <summary>The frame counter of the last frame to it.</summary>
    public uint SendCounter { get; init; }

    /// <summary>Without the key, so that it can be logged.</summary>
    public override string ToString() => $"{Address}{(LinkKey is null ? "" : " with a key of its own")}";
}
