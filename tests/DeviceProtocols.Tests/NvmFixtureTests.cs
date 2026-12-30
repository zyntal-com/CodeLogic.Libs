using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.ZWave.Nvm;
using Xunit.Abstractions;

namespace DeviceProtocols.Tests;

/// <summary>
/// The backups of real controllers zwave-js tests with, which are not in this repository. Skips unless
/// CL_ZWAVE_TEST_NVM_FIXTURES is the path of <c>packages/nvmedit</c> in a zwave-js checkout.
/// </summary>
public partial class NvmFixtureTests(ITestOutputHelper output)
{
    private static readonly string? Root = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_NVM_FIXTURES");

    private bool Skip()
    {
        if (!string.IsNullOrEmpty(Root)) return false;
        output.WriteLine("CL_ZWAVE_TEST_NVM_FIXTURES not set; skipped.");
        return true;
    }

    private static string[] Files(string folder) => [.. Directory.GetFiles(Path.Combine(Root!, "test", "fixtures", folder)).Order(StringComparer.Ordinal)];

    // Without nulls, sorted by name, so only the values count.
    private static string Normalize(string json)
    {
        return Sort(JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }))!.ToJsonString();

        static JsonNode? Sort(JsonNode? node) => node switch
        {
            JsonObject o => new JsonObject(o.Where(p => p.Value is not null).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sort(p.Value)))),
            JsonArray a => new JsonArray([.. a.Select(Sort)]),
            JsonValue v when v.GetValueKind() == JsonValueKind.Number => JsonValue.Create(double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture)),
            _ => node?.DeepClone(),
        };
    }

    private static Dictionary<string, string> Snapshots() =>
        SnapshotPattern().Matches(File.ReadAllText(Path.Combine(Root!, "src", "__snapshots__", "convert.test.ts.snap")).ReplaceLineEndings("\n"))
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    [GeneratedRegex(@"exports\[`(.+?) 1`\] = `\n(.*?)\n`;", RegexOptions.Singleline)]
    private static partial Regex SnapshotPattern();

    [Fact]
    public void Binary_backups_match_the_snapshots()
    {
        if (Skip()) return;
        var snapshots = Snapshots();
        foreach (var file in Files("nvm_700_binary"))
            Check($"700-series, binary to JSON -> {Path.GetFileName(file)}", NvmJson.Serialize(NvmConverter.Read700(File.ReadAllBytes(file)).ValueOrThrow()));
        foreach (var file in Files("nvm_500_binary"))
            Check($"500-series, binary to JSON -> {Path.GetFileName(file)}", NvmJson.Serialize(NvmConverter.Read500(File.ReadAllBytes(file)).ValueOrThrow()));
        foreach (var file in Files("nvm_500_json"))
        {
            var model = NvmJson.Deserialize500(File.ReadAllText(file)).ValueOrThrow();
            Check($"500 to 700 series JSON conversion -> {Path.GetFileName(file)}", NvmJson.Serialize(NvmConverter.Convert500To700(model, true).ValueOrThrow()));
        }
        Assert.Empty(snapshots); // all were used

        void Check(string name, string actual)
        {
            Assert.True(snapshots.Remove(name, out var expected), name);
            Assert.True(Normalize(expected) == Normalize(actual), name);
            output.WriteLine(name);
        }
    }

    [Fact]
    public void Writing_a_backup_again_gives_the_same_bytes()
    {
        if (Skip()) return;
        foreach (var file in Files("nvm_700_invariants"))
        {
            var nvm = File.ReadAllBytes(file);
            var version = Regex.Match(Path.GetFileName(file), @"_(\d+\.\d+\.\d+)[_.]").Groups[1].Value;
            Assert.True(nvm.AsSpan().SequenceEqual(NvmConverter.Write700(NvmConverter.Read700(nvm).ValueOrThrow(), version).ValueOrThrow()), file);
            output.WriteLine(Path.GetFileName(file));
        }
        foreach (var file in Files("nvm_500_invariants"))
        {
            var nvm = File.ReadAllBytes(file);
            var model = NvmConverter.Read500(nvm).ValueOrThrow();
            Assert.True(nvm.AsSpan().SequenceEqual(NvmConverter.Write500(model, model.Controller.ProtocolVersion).ValueOrThrow()), file);
            output.WriteLine(Path.GetFileName(file));
        }
    }

    [Fact]
    public void Json_survives_writing_and_reading()
    {
        if (Skip()) return;
        foreach (var file in Files("nvm_700_json"))
        {
            var json = File.ReadAllText(file);
            var model = NvmJson.Deserialize700(json).ValueOrThrow();
            var read = NvmConverter.Read700(NvmConverter.Write700(model, model.Controller.ApplicationVersion).ValueOrThrow()).ValueOrThrow();
            if (model.Meta is null) read = read with { Meta = null };
            Assert.True(Normalize(json) == Normalize(NvmJson.Serialize(read)), file);
            output.WriteLine(Path.GetFileName(file));
        }
        foreach (var file in Files("nvm_500_json"))
        {
            // By way of the 700 series, and to an image and back.
            var model = NvmJson.Deserialize500(File.ReadAllText(file)).ValueOrThrow();
            var back = NvmConverter.Convert700To500(NvmConverter.Convert500To700(model, true).ValueOrThrow()).ValueOrThrow();
            string Compared(Nvm500Model m) => Normalize(NvmJson.Serialize(m with { Meta = null, Controller = m.Controller with { ApplicationData = null } }));
            Assert.True(Compared(model) == Compared(back), file);
            var read = NvmConverter.Read500(NvmConverter.Write500(model, model.Controller.ProtocolVersion).ValueOrThrow()).ValueOrThrow();
            Assert.True(Normalize(NvmJson.Serialize(model)) == Normalize(NvmJson.Serialize(read)), file);
            output.WriteLine(Path.GetFileName(file));
        }
    }

    [Fact]
    public void Every_backup_can_be_restored_on_every_controller()
    {
        if (Skip()) return;
        string[] files = [.. Files("nvm_500_binary"), .. Files("nvm_700_binary")];
        var count = 0;
        foreach (var source in files)
        {
            var sourceNvm = File.ReadAllBytes(source);
            foreach (var target in files)
            {
                var targetNvm = File.ReadAllBytes(target);
                var migrated = NvmConverter.Migrate(sourceNvm, targetNvm).ValueOrThrow();
                var (homeId, nodes) = Network(migrated);
                Assert.Equal(Network(sourceNvm).HomeId, homeId);
                Assert.Equal(Network(sourceNvm).Nodes, nodes);
                Assert.Equal(NvmEditor.Open(targetNvm).ValueOrThrow().Series, NvmEditor.Open(migrated).ValueOrThrow().Series);
                count++;
            }
        }
        output.WriteLine($"{count} migrations");

        static (uint HomeId, string Nodes) Network(byte[] nvm)
        {
            var editor = NvmEditor.Open(nvm).ValueOrThrow();
            return (editor.Get(NvmProperties.HomeId).ValueOrThrow(), string.Join(",", editor.Get(NvmProperties.NodeIds).ValueOrThrow()));
        }
    }
}
