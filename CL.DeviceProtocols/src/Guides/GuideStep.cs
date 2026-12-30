using System.Globalization;
using System.Text.Json.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Guides;

/// <summary>The kinds of steps. An application that can draw these can run every guide.</summary>
public enum GuideStepKind
{
    /// <summary>Something to read or do. It goes on with one of the actions.</summary>
    Show,
    /// <summary>Something to fill in: <see cref="GuideStep.Fields"/>.</summary>
    Ask,
    /// <summary>The guide waits for something that a person does, e.g. a pressed button. It goes on by itself.</summary>
    Wait,
    /// <summary>The library is busy. It goes on by itself.</summary>
    Work,
    /// <summary>The guide is over: <see cref="GuideStep.Outcome"/>.</summary>
    End,
}

/// <summary>What a person can do in a step.</summary>
public enum GuideAction
{
    /// <summary>Go on.</summary>
    Next,
    /// <summary>Send what was filled in.</summary>
    Answer,
    /// <summary>Go on without this step.</summary>
    Skip,
    /// <summary>Try again what did not work.</summary>
    Retry,
    /// <summary>Stop the guide.</summary>
    Cancel,
}

/// <summary>How a guide ended.</summary>
public enum GuideOutcome
{
    /// <summary>It worked.</summary>
    Done,
    /// <summary>It did not work.</summary>
    Failed,
    /// <summary>Someone stopped it, or nobody answered for a long time.</summary>
    Cancelled,
}

/// <summary>One step of a running guide: everything an application needs to show it.</summary>
public sealed record GuideStep
{
    /// <summary>The number of the step. An answer names it, so that one for an earlier step has no effect.</summary>
    public int Number { get; init; }

    /// <summary>Goes up with everything that changes, also within a step.</summary>
    public int Revision { get; init; }

    /// <summary>What kind of step it is.</summary>
    public required GuideStepKind Kind { get; init; }

    /// <summary>What to tell.</summary>
    public required GuideText Text { get; init; }

    /// <summary>More about it, e.g. a list of hints.</summary>
    public IReadOnlyList<GuideText> Details { get; init; } = [];

    /// <summary>What went wrong, or null. The step then offers <see cref="GuideAction.Retry"/>.</summary>
    public GuideText? Problem { get; init; }

    /// <summary>What to fill in.</summary>
    public IReadOnlyList<FunctionArgument> Fields { get; init; } = [];

    /// <summary>The buttons to show.</summary>
    public IReadOnlyList<GuideAction> Actions { get; init; } = [];

    /// <summary>When it stops waiting, or null for no limit.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>How far the work is, from 0 to 1, or null when that is not known.</summary>
    public double? Progress { get; init; }

    /// <summary>How the guide ended, or null while it runs.</summary>
    public GuideOutcome? Outcome { get; init; }

    /// <summary>Why it failed, or null.</summary>
    public Error? Error { get; init; }

    /// <summary>What the guide made, e.g. the new device, or null. Not in the JSON.</summary>
    public object? Data { get; init; }

    /// <summary>The step as JSON, for a web page.</summary>
    /// <param name="translate">Returns the translation of a key, or null for the English text.</param>
    public JsonObject ToJson(Func<string, string?>? translate = null)
    {
        string Say(GuideText t) => translate is null ? t.Text : t.Translate(translate);
        var o = new JsonObject
        {
            ["number"] = Number, ["revision"] = Revision, ["kind"] = DeviceJson.Camel(Kind), ["text"] = Say(Text), ["key"] = Text.Key,
            ["actions"] = new JsonArray([.. Actions.Select(a => (JsonNode)DeviceJson.Camel(a))]),
        };
        if (Details.Count > 0) o["details"] = new JsonArray([.. Details.Select(d => (JsonNode)Say(d))]);
        if (Problem is { } p) o["problem"] = Say(p);
        if (Until is { } u) o["until"] = u.ToString("O", CultureInfo.InvariantCulture);
        if (Progress is { } done) o["progress"] = done;
        if (Outcome is { } end) o["outcome"] = DeviceJson.Camel(end);
        if (Error is { } e) o["error"] = e.Code;
        if (Fields.Count > 0) o["fields"] = new JsonArray([.. Fields.Select(f => (JsonNode)DeviceJson.Argument(f))]);
        return o;
    }
}
