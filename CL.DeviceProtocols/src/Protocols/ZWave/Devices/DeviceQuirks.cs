using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>Some endpoints of a device, or all of them.</summary>
public sealed class EndpointSet
{
    private readonly HashSet<int>? _endpoints;

    private EndpointSet() { }

    /// <summary>These endpoints; 0 is the device itself.</summary>
    public EndpointSet(params IReadOnlyList<int> endpoints) => _endpoints = [.. endpoints];

    /// <summary>Every endpoint.</summary>
    public static EndpointSet All { get; } = new();

    /// <summary>Whether it is every endpoint.</summary>
    public bool IsAll => _endpoints is null;

    /// <summary>Whether an endpoint is one of them.</summary>
    public bool Contains(byte endpoint) => _endpoints?.Contains(endpoint) ?? true;
}

/// <summary>A command class that a device has but does not tell about.</summary>
/// <param name="CommandClass">The command class.</param>
/// <param name="Endpoint">The endpoint that has it.</param>
public sealed record AddedClass(CommandClasses CommandClass, byte Endpoint = 0)
{
    /// <summary>Whether it is supported.</summary>
    public bool IsSupported { get; init; } = true;

    /// <summary>Whether the device controls others with it.</summary>
    public bool IsControlled { get; init; }

    /// <summary>Whether it only works encrypted.</summary>
    public bool IsSecure { get; init; }

    /// <summary>Its version, or null to keep what is known (1 when nothing is).</summary>
    public byte? Version { get; init; }
}

/// <summary>A command class that a device claims to have but that does not work: it is not used, and what comes in with it is ignored.</summary>
/// <param name="CommandClass">The command class.</param>
/// <param name="Endpoints">Where it does not work.</param>
public sealed record RemovedClass(CommandClasses CommandClass, EndpointSet Endpoints);

/// <summary>What an old alarm report (version 1, with numbers of the manufacturer) means.</summary>
/// <param name="AlarmType">The alarm type.</param>
/// <param name="AlarmLevel">The alarm level, or null for any.</param>
/// <param name="NotificationType">The standard notification type it stands for.</param>
/// <param name="NotificationEvent">The standard event it stands for.</param>
/// <param name="LevelIs">What the alarm level is: the name of an event parameter, e.g. <c>userId</c> or <c>batteryLevel</c>, or null.</param>
public sealed record AlarmMeaning(byte AlarmType, byte? AlarmLevel, byte NotificationType, byte NotificationEvent, string? LevelIs = null);

/// <summary>A notification type and event.</summary>
/// <param name="Type">The type.</param>
/// <param name="Event">The event or state.</param>
public readonly record struct NotificationRef(byte Type, byte Event);

/// <summary>
/// What a notification of the device means instead: <see cref="Becomes"/> another one, or the end of the states in
/// <see cref="Idles"/> or <see cref="Clears"/>.
/// </summary>
/// <param name="From">What the device sends.</param>
public sealed record NotificationMeaning(NotificationRef From)
{
    /// <summary>The notification it stands for, or null.</summary>
    public NotificationRef? Becomes { get; init; }

    /// <summary>States that are over: they become idle.</summary>
    public IReadOnlyList<NotificationRef> Idles { get; init; } = [];

    /// <summary>States that are not known any more.</summary>
    public IReadOnlyList<NotificationRef> Clears { get; init; } = [];
}

/// <summary>
/// How a device differs from the Z-Wave specification, and so how to work with it. Everything is off by default. A device class
/// returns it from <see cref="ZWavePart.Quirks"/>; it may depend on the firmware (<see cref="ZWavePart.Traits"/>).
/// </summary>
public sealed record DeviceQuirks
{
    /// <summary>A device that follows the specification.</summary>
    public static DeviceQuirks None { get; } = new();

    /// <summary>What it means with a Basic Set.</summary>
    public BasicSetMeaning BasicSet { get; init; }

    /// <summary>What it means with a Basic Report.</summary>
    public BasicReportMeaning BasicReport { get; init; }

    /// <summary>Set commands that report the state of the device: Binary Switch and Thermostat Mode.</summary>
    public IReadOnlyList<CommandClasses> SetsAreReports { get; init; } = [];

    /// <summary>Whether a Multilevel Switch Set is something that happened, e.g. on a remote.</summary>
    public bool LevelSetIsEvent { get; init; }

    /// <summary>The number encoding it accepts, or null for the smallest one.</summary>
    public NumberEncoding? Numbers { get; init; }

    /// <summary>Whether it only understands commands in the version it has, without the fields that later versions added.</summary>
    public bool NeedsItsOwnVersion { get; init; }

    /// <summary>Command classes to add.</summary>
    public IReadOnlyList<AddedClass> AddedClasses { get; init; } = [];

    /// <summary>Command classes to leave out.</summary>
    public IReadOnlyList<RemovedClass> RemovedClasses { get; init; } = [];

    /// <summary>Endpoints to keep although they look unnecessary, or null.</summary>
    public EndpointSet? KeptEndpoints { get; init; }

    /// <summary>Endpoints to ignore, or null.</summary>
    public EndpointSet? RemovedEndpoints { get; init; }

    /// <summary>Whether the device itself does something else than its endpoints, so that both are shown.</summary>
    public bool KeepsRootValues { get; init; }

    /// <summary>The endpoint that reports of the device itself are about, or null.</summary>
    public byte? RootReportsEndpoint { get; init; }

    /// <summary>Whether it puts the endpoint that sends a report in the field for the receiver.</summary>
    public bool SwapsEndpoints { get; init; }

    /// <summary>What its old alarm reports mean.</summary>
    public IReadOnlyList<AlarmMeaning> Alarms { get; init; } = [];

    /// <summary>What its notifications mean when it is something else than they say.</summary>
    public IReadOnlyList<NotificationMeaning> Notifications { get; init; } = [];

    /// <summary>Whether it never says that a notification is over: states then become idle after 5 minutes.</summary>
    public bool NotificationsNeedReset { get; init; }

    /// <summary>How long it may take to answer, or null for the usual time.</summary>
    public TimeSpan? ReportTimeout { get; init; }

    /// <summary>How long to wait before its values are read when it says that something changed.</summary>
    public TimeSpan RefreshDelay { get; init; }

    /// <summary>Whether its values are not read again when they are old, because it answers wrongly.</summary>
    public bool NoAutoRefresh { get; init; }

    /// <summary>Whether it is not asked for the names of its parameters.</summary>
    public bool NoParameterNames { get; init; }

    /// <summary>Whether it is not asked for the descriptions of its parameters.</summary>
    public bool NoParameterInfo { get; init; }

    /// <summary>How many groups can send a scene, or null for the number of association groups.</summary>
    public int? SceneGroups { get; init; }

    /// <summary>Whether data of its keypad that breaks the rules of the specification is accepted.</summary>
    public bool LooseKeypadData { get; init; }

    /// <summary>Whether its clock is set in UTC, because it knows its time zone.</summary>
    public bool ClockIsUtc { get; init; }

    /// <summary>Whether a command class does not work on an endpoint.</summary>
    public bool Removes(CommandClasses commandClass, byte endpoint)
    {
        foreach (var r in RemovedClasses)
        {
            if (r.CommandClass == commandClass && r.Endpoints.Contains(endpoint)) return true;
        }
        return false;
    }

    /// <summary>Whether a command class is added to an endpoint.</summary>
    public bool Adds(CommandClasses commandClass, byte endpoint) => AddedClasses.Any(a => a.CommandClass == commandClass && a.Endpoint == endpoint && a.IsSupported);
}
