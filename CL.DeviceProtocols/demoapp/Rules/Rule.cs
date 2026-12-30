using System.Text.Json;

namespace DeviceProtocols.Demo.Rules;

// A rule: when something happens, if this is so, then do that, else do something else. Plain data, kept as JSON. Nothing in it is about one
// protocol: a device is its key ("House/5"), and states and functions have the same names for all of them.

/// <summary>A rule.</summary>
public sealed record Rule
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool Enabled { get; init; } = true;

    /// <summary>What starts it: any of them. Without one it only runs by hand.</summary>
    public List<RuleTrigger> When { get; init; } = [];

    /// <summary>What must be so, or null for always.</summary>
    public RuleCondition? If { get; init; }

    public List<RuleStep> Then { get; init; } = [];
    public List<RuleStep> Else { get; init; } = [];

    /// <summary>When it starts again while it still runs: true begins from the top (a light that stays on while there is motion), false lets the first one finish.</summary>
    public bool Restarts { get; init; } = true;
}

/// <summary>A device in a rule. Its name and product are remembered, so that a rule can still say what it meant when the device is gone.</summary>
public sealed record DeviceRef(string Key, string? Name = null, string? Product = null);

/// <summary>What starts a rule.</summary>
public sealed record RuleTrigger
{
    /// <summary>"state", "button", "time" or "online".</summary>
    public string Kind { get; init; } = "state";
    public DeviceRef? Device { get; init; }

    /// <summary>state: the state, its endpoint, how it is compared ("changes", "is", "isNot", "above", "below") and with what.</summary>
    public string? State { get; init; }
    public byte Endpoint { get; init; }
    public string Op { get; init; } = "is";
    public JsonElement? Value { get; init; }

    /// <summary>state: how long it must stay like that first, or null.</summary>
    public double? ForSeconds { get; init; }

    /// <summary>button: which one (null: any), and what is done with it.</summary>
    public int? Button { get; init; }
    /// <summary>button of a keypad: only with the tag or code in this slot; null for any.</summary>
    public int? Slot { get; init; }
    public string Action { get; init; } = "pressed";
    public int Presses { get; init; } = 1;

    /// <summary>time: "07:30", and the days (0 is Sunday; empty: every day).</summary>
    public string? At { get; init; }
    public List<int> Days { get; init; } = [];

    /// <summary>online: whether the device answers again, or stopped answering.</summary>
    public bool Online { get; init; }
}

/// <summary>What must be so.</summary>
public sealed record RuleCondition
{
    /// <summary>"all", "any" and "none" of <see cref="Items"/>; "state", "time" (from-to), "days" or "online".</summary>
    public string Kind { get; init; } = "all";
    public List<RuleCondition> Items { get; init; } = [];
    public DeviceRef? Device { get; init; }
    public string? State { get; init; }
    public byte Endpoint { get; init; }
    public string Op { get; init; } = "is";
    public JsonElement? Value { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public List<int> Days { get; init; } = [];
    public bool Online { get; init; } = true;
}

/// <summary>What a rule does.</summary>
public sealed record RuleStep
{
    /// <summary>"run", "wait", "notify", "stop", or "if" with its own then and else.</summary>
    public string Kind { get; init; } = "run";

    /// <summary>run: a device, or everything in an object of the home, or everything ("*").</summary>
    public DeviceRef? Device { get; init; }
    public int? Object { get; init; }
    public bool Everything { get; init; }
    public string? Function { get; init; }
    public Dictionary<string, JsonElement> Arguments { get; init; } = [];

    /// <summary>wait: how long.</summary>
    public double Seconds { get; init; }

    /// <summary>notify: what to tell. {device.state} in it is replaced: {House/5.temperature}.</summary>
    public string? Text { get; init; }

    public RuleCondition? If { get; init; }
    public List<RuleStep> Then { get; init; } = [];
    public List<RuleStep> Else { get; init; } = [];
}

/// <summary>Something about a rule that cannot work.</summary>
/// <param name="Where">The part, e.g. <c>then[0]</c>.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="IsError">Whether it cannot be saved like this.</param>
public sealed record RuleProblem(string Where, string Message, bool IsError);

/// <summary>Whether a condition is so now, and why.</summary>
public sealed record RuleCheck(string Text, bool Result, IReadOnlyList<RuleCheck> Items);

/// <summary>One run of a rule.</summary>
public sealed class RuleRun
{
    public required string RuleId { get; init; }
    public required string Name { get; init; }
    public required DateTimeOffset At { get; init; }

    /// <summary>What started it.</summary>
    public required string Reason { get; init; }

    /// <summary>"then" or "else".</summary>
    public string? Branch { get; set; }

    /// <summary>"running", "done", "failed" or "stopped".</summary>
    public string Status { get; set; } = "running";
    public List<RuleRunStep> Steps { get; } = [];
}

/// <summary>What one step did.</summary>
public sealed record RuleRunStep(string Text, bool Ok, string? Message);
