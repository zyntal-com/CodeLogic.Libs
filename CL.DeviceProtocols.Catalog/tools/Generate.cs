// Writes a class file for every product in the zwave-js device database:
//
//   dotnet run CL.DeviceProtocols.Catalog/tools/Generate.cs -- <folder of zwave-js> [--only 0x010f/fgs-223.json,...] [--out <folder>]
//
// Output: src/<Manufacturer>/<Device>/<Device>.g.cs, a list per manufacturer, and Catalog.g.cs and Vendors.g.cs for all of them. The Zigbee products are made by the
// tools in zigbee/, and are left alone; they are in the same lists. Files ending in
// .g.cs are replaced every time. Never edit them; instead:
// - add to a product in files of your own next to it: they are parts of the same classes, with "partial void Customize()" for the settings and the
//   Z-Wave part, or a class for a part that it does not have yet (functions, guides, setup);
// - or write <Device>.cs by hand with an Entry of its own. Products listed there are left out here.
// Websites of manufacturers are in vendors.json.
//
// It stops at anything it does not know, so that nothing of a newer zwave-js gets lost without notice.
// With --only it writes just these products, and leaves every other file alone.
#:property PublishAot=false
#:property CLStrongName=false
#:property GenerateDocumentationFile=false

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// Numbers and names are the same on every machine.
CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
if (args.Length == 0 || !Directory.Exists(Path.Combine(args[0], "packages/config/config/devices")))
{
    Console.Error.WriteLine("Usage: dotnet run Generate.cs -- <folder of zwave-js> [--only <file>,...] [--out <folder>]");
    return 1;
}
return new Generator(Path.GetFullPath(args[0]), Path.GetFullPath(Option("--out") ?? Path.Combine(Here(), "../src")), Here(), Option("--only")?.Split(',').ToHashSet()).Run();

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

internal sealed partial class Generator(string zwaveJs, string output, string tools, IReadOnlySet<string>? only)
{
    private readonly string _root = Path.Combine(zwaveJs, "packages/config/config/devices");
    private readonly string _version = JsonNode.Parse(File.ReadAllText(Path.Combine(zwaveJs, "packages/config/package.json")))!["version"]!.GetValue<string>();
    private readonly Dictionary<string, JsonNode> _files = [];
    private readonly Dictionary<string, string> _commandClasses = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _problems = [];
    private readonly SortedDictionary<string, int> _counts = [];

    // Fixes this library does not need.
    private static readonly HashSet<string> NotNeeded =
    [
        "disableStrictMeasurementValidation", // readings are not checked against the supported types in the first place
        "disableCallbackFunctionTypeCheck",   // for sticks, not for devices
    ];

    // Brands that are known under another name.
    private static readonly Dictionary<string, string> Aliases = new() { ["AEON Labs"] = "Aeotec", ["Fibargroup"] = "Fibaro" };

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        // Members of DeviceSettings, and of every object.
        "Groups", "Defined", "Known", "IsComplete", "Device", "IsAttached", "OnAttached", "Find", "For", "Add", "Variant", "Item", "GetEnumerator", "Equals", "GetHashCode", "GetType", "ToString", "MemberwiseClone", "Finalize", "Customize",
    };

    private readonly Dictionary<string, string> _settingGroups =
        JsonNode.Parse(File.ReadAllText(Path.Combine(tools, "setting-groups.json")))!.AsObject()
            .SelectMany(group => group.Value!.AsArray().Select(name => (Name: name!.GetValue<string>(), Group: group.Key)))
            .ToDictionary(pair => pair.Name, pair => pair.Group);
    private readonly JsonObject _groupOverrides = JsonNode.Parse(File.ReadAllText(Path.Combine(tools, "setting-group-overrides.json")))!.AsObject();

    public int Run()
    {
        ReadCommandClasses();
        var written = new Dictionary<string, string>();
        var own = OwnDevices();
        var ownIds = own.SelectMany(o => o.Ids).ToHashSet();
        var brands = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var devices = new List<Entry>();
        foreach (var o in own) brands.TryAdd(o.Brand, o.Brand);
        var all = Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories).Where(f => !f.Replace('\\', '/').Contains("/templates/"))
            .Select(f => BrandOf(Text(((JsonObject)Load(f))["manufacturer"]!))).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.Replace('\\', '/').Contains("/templates/")).OrderBy(f => f, StringComparer.Ordinal))
        {
            var json = (JsonObject)Load(file);
            var ids = json["devices"]!.AsArray().Select(d => (Hex(json["manufacturerId"]!), Hex(d!["productType"]!), Hex(d["productId"]!))).ToList();
            if (ids.All(ownIds.Contains)) { Count("written by hand"); continue; }
            var manufacturer = Aliases.GetValueOrDefault(Text(json["manufacturer"]!), Text(json["manufacturer"]!));
            var brand = BrandOf(manufacturer);
            // "Philio" and "Philio Technology" are one brand.
            if (all.Contains(TechnologyForm().Replace(brand, "")) || brands.ContainsKey(TechnologyForm().Replace(brand, ""))) brand = TechnologyForm().Replace(brand, "");
            brands.TryAdd(brand, brand);
            devices.Add(new Entry(brands[brand], manufacturer, Path.GetFileNameWithoutExtension(file).ToLowerInvariant(), Source(file), json, ids));
        }

        // The names below come from all of them, so that one written alone gets the same name.
        // Class names: from the label; products of a brand with the same one get their firmware or IDs added.
        foreach (var same in devices.GroupBy(d => (d.Brand, Name: ClassName(d)), new PairComparer()))
        {
            var taken = own.Where(o => o.Brand == same.Key.Brand).Select(o => o.Class).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var several = same.Count() > 1 || taken.Contains(same.Key.Name);
            foreach (var d in same)
            {
                var (min, max) = Firmware(d.Json);
                var name = same.Key.Name;
                if (several && (min is not null || max is not null)) name += min is null ? $"UpTo{max!.Replace('.', '_')}" : $"From{min.Replace('.', '_')}";
                if (several && taken.Contains(name)) name += $"_{d.Ids[0].Item2:X4}_{d.Ids[0].Item3:X4}";
                while (!taken.Add(name)) name += "B";
                d.Class = name;
            }
        }

        // IDs: brand and file. A brand with several manufacturer IDs can have the same file twice.
        var usedIds = own.Select(o => o.Id).ToHashSet();
        foreach (var d in devices)
        {
            d.Id = $"{Slug(d.Brand)}/{Slug(d.File)}";
            if (!usedIds.Add(d.Id) && !usedIds.Add(d.Id += $"-{d.Ids[0].Item1:x4}")) Problem(d, $"the ID {d.Id} is taken");
        }

        var manufacturers = devices.Select(d => d.Manufacturer).ToList();
        ReadVendors(manufacturers);
        if (only is not null)
        {
            devices.RemoveAll(d => !only.Contains(d.Source));
            foreach (var missing in only.Except(devices.Select(d => d.Source))) Problem(null, $"{missing} is not there");
            foreach (var brand in brands.Keys.Where(b => own.All(o => o.Brand != b) && devices.All(d => d.Brand != b)).ToList()) brands.Remove(brand);
        }
        foreach (var d in devices) written[Path.Combine(output, d.Brand, d.Class, d.Class + ".g.cs")] = Device(d);
        written[Path.Combine(output, "Vendors.g.cs")] = VendorList();

        if (_problems.Count > 0)
        {
            foreach (var p in _problems.Distinct().Take(60)) Console.Error.WriteLine(p);
            Console.Error.WriteLine($"{_problems.Distinct().Count()} problems; nothing was written.");
            return 1;
        }
        foreach (var old in only is not null || !Directory.Exists(output) ? [] : Directory.EnumerateFiles(output, "*.g.cs", SearchOption.AllDirectories).Where(f => !written.ContainsKey(f) && !IsShared(f)).ToList())
        {
            File.Delete(old);
            for (var dir = Path.GetDirectoryName(old)!; dir != output && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir)!) Directory.Delete(dir);
        }
        foreach (var (path, text) in written)
        {
            // Line feeds, as .editorconfig says. A checkout that turned them into CRLF is not written again for that alone.
            var lines = text.Replace("\r\n", "\n");
            if (File.Exists(path) && File.ReadAllText(path).Replace("\r\n", "\n") == lines) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, lines);
        }
        WriteLists();
        Console.WriteLine($"zwave-js {_version}: {devices.Count} classes of {brands.Values.Distinct().Count()} brands, and {own.Count} written by hand");
        foreach (var (what, n) in _counts) Console.WriteLine($"  {n,6}  {what}");
        return 0;
    }

    // Files of the products of other protocols, and the lists of all of them.
    private static bool IsShared(string file) => file.EndsWith(".zigbee.g.cs", StringComparison.Ordinal) || file.EndsWith(".more.g.cs", StringComparison.Ordinal) || file.EndsWith("Devices.g.cs", StringComparison.Ordinal) || Path.GetFileName(file) == "Catalog.g.cs";

    // The lists have the products of every protocol, so they are made from the files that are there. zigbee/lists.cjs writes the same.
    private void WriteLists()
    {
        void Save(string path, string text)
        {
            var lines = text.Replace("\r\n", "\n");
            if (!File.Exists(path) || File.ReadAllText(path).Replace("\r\n", "\n") != lines) File.WriteAllText(path, lines);
        }
        var brands = new List<string>();
        foreach (var brand in Directory.GetDirectories(output).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal))
        {
            var classes = Directory.GetDirectories(Path.Combine(output, brand)).Where(d => Directory.EnumerateFiles(d, "*.cs").Any(f => File.ReadAllText(f).Contains("DeviceEntry Entry {", StringComparison.Ordinal)))
                .Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal).ToList();
            var list = Path.Combine(output, brand, brand + "Devices.g.cs");
            if (classes.Count == 0) { File.Delete(list); continue; }
            brands.Add(brand);
            Save(list, Brand(brand, classes));
        }
        Save(Path.Combine(output, "Catalog.g.cs"), All(brands));
    }

    private sealed record Entry(string Brand, string Manufacturer, string File, string Source, JsonObject Json, List<(int, int, int)> Ids)
    {
        public string Class { get; set; } = "";
        public string Id { get; set; } = "";
    }

    private sealed class PairComparer : IEqualityComparer<(string Brand, string Name)>
    {
        public bool Equals((string Brand, string Name) a, (string Brand, string Name) b) => a.Item1 == b.Item1 && a.Item2.Equals(b.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Brand, string Name) v) => HashCode.Combine(v.Item1, v.Item2.ToUpperInvariant());
    }

    // ── A device ─────────────────────────────────────────────────────────────

    private string Device(Entry d)
    {
        var json = d.Json;
        var known = new[] { "manufacturer", "manufacturerId", "label", "description", "devices", "firmwareVersion", "preferred", "associations", "endpoints", "endpointGroups", "paramInformation", "scenes", "metadata", "compat", "proprietary" };
        foreach (var (key, _) in json) if (!known.Contains(key)) Problem(d, $"unknown property {key}");

        var usings = new SortedSet<string>(StringComparer.Ordinal);
        var constructor = new List<string>();
        var members = new List<string>();
        Associations(d, constructor);
        Compat(d, constructor, members, usings);
        if (json["proprietary"] is JsonObject proprietary)
        {
            foreach (var (key, value) in proprietary)
            {
                // The only one so far: Fibaro's own commands for venetian blinds.
                if (key == "fibaroCCs" && value!.AsArray().Select(v => v!.GetValue<int>()).SequenceEqual([0x26])) constructor.Add("AddFeature(new FibaroBlinds());");
                else Problem(d, $"unknown proprietary {key}");
            }
        }
        var settings = Settings(d);

        var label = Text(json["label"]!, last: true);
        var name = $"{Known(d.Manufacturer)} {Without(d.Manufacturer, label)}";
        var description = Text(json["description"]!, last: true);
        var s = new StringBuilder();
        s.Append($"""
            // <auto-generated>
            // From the zwave-js device database {_version}, {d.Source}. Copyright (c) AlCalzone, MIT license (see THIRD-PARTY-NOTICES.md).
            // Written by tools/Generate.cs. Add to it in files of your own next to it.
            // </auto-generated>
            #nullable enable

            """);
        if (constructor.Count > 0 || members.Count > 0) usings.Add("CL.DeviceProtocols.Protocols.ZWave.Devices");
        usings.Add("CL.DeviceProtocols.Protocols.ZWave.Devices"); // the connection
        foreach (var u in usings) s.Append($"using {u};\n");
        s.Append($"\nnamespace CL.DeviceProtocols.Catalog.{d.Brand};\n\n");
        s.Append($"/// <summary>{Xml(name)}: {Xml(Sentence(description))}</summary>\n");
        s.Append($"public partial class {d.Class} : Device\n{{\n");
        s.Append("    /// <summary>The product in the catalogue.</summary>\n");
        var ids = string.Join(", ", d.Ids.Distinct().Select(i => $"new(0x{i.Item1:X4}, 0x{i.Item2:X4}, 0x{i.Item3:X4})"));
        var (min, max) = Firmware(json);
        var init = new List<string>();
        if (min is not null) init.Add($"FirmwareMin = new({VersionArguments(min)})");
        if (max is not null) init.Add($"FirmwareMax = new({VersionArguments(max)})");
        s.Append($"    public static DeviceEntry Entry {{ get; }} = new({Quote(d.Id)}, {Quote(name)}, () => new {d.Class}(),\n        new ZWaveConnection([{ids}]){(init.Count == 0 ? "" : $" {{ {string.Join(", ", init)} }}")})");
        s.Append(json["preferred"]?.GetValue<bool>() == true ? "\n    {\n        IsPreferred = true,\n    };\n" : ";\n");
        s.Append($"\n    /// <inheritdoc/>\n    public override {d.Class}Info Info {{ get; }} = new();\n");
        if (settings is not null) s.Append($"\n    /// <inheritdoc/>\n    public override {d.Class}Settings Settings {{ get; }} = new();\n");
        var hasPart = constructor.Count > 0 || members.Count > 0;
        if (hasPart) s.Append($"\n    /// <inheritdoc/>\n    public override IReadOnlyList<ProtocolPart> Protocols {{ get; }} = [new {d.Class}ZWave()];\n");
        s.Append("}\n\n");
        Info(d, s, name);
        if (settings is not null) s.Append('\n').Append(settings);
        if (hasPart)
        {
            s.Append($"\n/// <summary>What Z-Wave needs to know about the {Xml(name)}.</summary>\npublic partial class {d.Class}ZWave : ZWavePart\n{{\n    /// <summary>Creates the part.</summary>\n    public {d.Class}ZWave()\n    {{\n");
            foreach (var line in constructor) s.Append($"        {line.Replace("\n", "\n        ")}\n");
            s.Append("        Customize();\n    }\n\n    partial void Customize();\n");
            foreach (var m in members) s.Append($"\n    {m.Replace("\n", "\n    ")}\n");
            s.Append("}\n");
        }
        return EmptyIndent().Replace(s.ToString(), "\n");
    }

    // The properties are set in the constructor. One that depends on the version of the device is overridden instead.
    private void Info(Entry d, StringBuilder s, string name)
    {
        var json = d.Json;
        var sets = new List<string> { $"Id = {Quote(d.Id)}", $"Vendor = Vendors.{VendorName(d.Manufacturer)}" };
        var overrides = new List<string>();
        void Property(string type, string property, string code, bool conditional)
        {
            if (conditional) overrides.Add($"    /// <inheritdoc/>\n    public override {type} {property} => {code.Replace("\n", "\n    ")};\n");
            else sets.Add($"{property} ={(code[0] == '\n' ? "" : " ")}{code}");
        }
        static bool Differs(JsonNode? value) => value is JsonArray a && a.Any(x => x is JsonObject o && o.ContainsKey("$if"));

        Property("string", "Name", Differs(json["label"]) ? Conditional(json["label"]!) : Quote(Without(d.Manufacturer, Text(json["label"]!))), Differs(json["label"]));
        Property("string?", "Description", Conditional(json["description"]!), Differs(json["description"]));
        if (json["metadata"] is JsonObject metadata)
        {
            var instructions = new List<string>();
            var instructionsDiffer = false;
            foreach (var (key, value) in metadata)
            {
                switch (key)
                {
                    case "inclusion": instructions.Add($"Add = {Conditional(value!)}"); instructionsDiffer |= Differs(value); break;
                    case "exclusion": instructions.Add($"Remove = {Conditional(value!)}"); instructionsDiffer |= Differs(value); break;
                    case "reset": instructions.Add($"Reset = {Conditional(value!)}"); instructionsDiffer |= Differs(value); break;
                    case "wakeup": instructions.Add($"WakeUp = {Conditional(value!)}"); instructionsDiffer |= Differs(value); break;
                    case "manual": Property("DeviceLinks", "Links", $"new() {{ Manual = {Conditional(value!)} }}", Differs(value)); Count("manuals"); break;
                    case "comments":
                        var notes = (value is JsonArray list ? list.Select(x => (JsonObject)x!) : [(JsonObject)value!]).ToList();
                        var differ = notes.Any(c => c["$if"] is not null);
                        Property("IReadOnlyList<string>", "Notes", $"\n[\n    {string.Join(",\n    ", notes.Select(c =>
                            Condition(d, c) is { } when ? $".. {when.Replace("v.", "Traits.")} ? [{Quote(Text(c["text"]!))}] : (string[])[]" : Quote(Text(c["text"]!))))},\n]", differ);
                        Count("notes");
                        break;
                    default: Problem(d, $"unknown metadata {key}"); break;
                }
            }
            if (instructions.Count > 0)
            {
                Count("instructions");
                Property("DeviceInstructions", "Instructions", $"new()\n{{\n    {string.Join(",\n    ", instructions)},\n}}", instructionsDiffer);
            }
        }
        if (json["scenes"] is JsonObject scenes)
        {
            Count("devices with named buttons");
            Property("IReadOnlyList<DeviceButton>", "Buttons", $"\n[\n    {string.Join(",\n    ", scenes.Select(x =>
            {
                Only(d, (JsonObject)x.Value!, "scene", "label", "description");
                return $"new({x.Key}, {Quote(Text(x.Value!["label"]!))}{(x.Value["description"] is { } t ? $", {Quote(Text(t))}" : "")})";
            }))},\n]", false);
        }
        if (json["endpoints"] is JsonObject endpoints)
        {
            foreach (var (_, e) in endpoints) Only(d, (JsonObject)e!, "endpoint", "label", "associations", "paramInformation", "$if");
            var named = endpoints.Where(e => e.Value!["label"] is not null).ToList();
            if (named.Count > 0)
            {
                Count("devices with named endpoints");
                // An endpoint that only some versions have keeps its name: without the endpoint it is never looked up.
                Property("IReadOnlyDictionary<int, string>", "Endpoints", $"new Dictionary<int, string> {{ {string.Join(", ", named.Select(e => $"[{e.Key}] = {Quote(Text(e.Value!["label"]!, last: true))}"))} }}", false);
            }
        }
        if (json["endpointGroups"] is JsonObject groups)
        {
            foreach (var (_, g) in groups) Only(d, (JsonObject)g!, "endpoint group", "label", "endpoints", "isMainDevice");
            Property("IReadOnlyList<DevicePart>", "Parts", $"[{string.Join(", ", groups.Select(g => $"new({Quote(Text(g.Value!["label"]!))}, [{string.Join(", ", g.Value["endpoints"]!.AsArray())}]{(g.Value["isMainDevice"]?.GetValue<bool>() == true ? ", IsMain: true" : "")})"))}]", false);
        }
        sets.Add($"Source = Sources.ZWaveJs({Quote(d.Source)})");
        sets.Add("Status = DeviceClassStatus.Generated");
        s.Append($"/// <summary>What the {Xml(name)} is.</summary>\npublic partial class {d.Class}Info : DeviceInfo\n{{\n    /// <summary>Fills it in.</summary>\n    public {d.Class}Info()\n    {{\n");
        foreach (var line in sets) s.Append($"        {line.Replace("\n", "\n        ")};\n");
        s.Append("    }\n");
        foreach (var o in overrides) s.Append('\n').Append(o);
        if (overrides.Count > 0) s.Append("\n    private DeviceTraits Traits => DeviceTraits.Of(this);\n");
        s.Append("}\n");
    }

    private void Associations(Entry d, List<string> constructor)
    {
        void Add(JsonObject all, int endpoint)
        {
            foreach (var (group, a) in all)
            {
                var o = (JsonObject)a!;
                Only(d, o, "association", "label", "description", "maxNodes", "isLifeline", "multiChannel", "$if");
                var init = new List<string>();
                if (o["description"] is { } text) init.Add($"Description = {Quote(Text(text))}");
                if (endpoint != 0) init.Add($"Endpoint = {endpoint}");
                if (o["multiChannel"]?.GetValue<bool>() is { } multiChannel) init.Add(multiChannel ? "EndpointOnly = true" : "NodeOnly = true");
                if (Condition(d, o) is { } when) init.Add($"When = v => {when}");
                var lifeline = o["isLifeline"]?.GetValue<bool>() == true;
                Count("association groups");
                constructor.Add(init.Count == 0
                    ? $"Association({group}, {Quote(Text(o["label"]!))}, maxNodes: {o["maxNodes"]}{(lifeline ? ", lifeline: true" : "")});"
                    : $"Association(new DeviceAssociation({group}, {Quote(Text(o["label"]!))}, {o["maxNodes"]}, {(lifeline ? "true" : "false")}) {{ {string.Join(", ", init)} }});");
            }
        }
        if (d.Json["associations"] is JsonObject root) Add(root, 0);
        if (d.Json["endpoints"] is not JsonObject endpoints) return;
        foreach (var (ep, e) in endpoints) if (e!["associations"] is JsonObject all) Add(all, int.Parse(ep, CultureInfo.InvariantCulture));
    }

    // ── Settings ─────────────────────────────────────────────────────────────

    private sealed record Setting(string Key, int Parameter, long? Mask, int Endpoint, string Label, string Address, string Initializer, string? Description)
    {
        public string Name { get; set; } = "";
    }

    private string? Settings(Entry d)
    {
        var all = new List<Setting>();
        if (d.Json["paramInformation"] is { } own) all.AddRange(Parameters(d, own, 0));
        if (d.Json["endpoints"] is JsonObject endpoints)
        {
            foreach (var (ep, e) in endpoints) if (e!["paramInformation"] is { } p) all.AddRange(Parameters(d, p, int.Parse(ep, CultureInfo.InvariantCulture)));
        }
        if (all.Count == 0) { Count("devices without settings"); return null; }

        // Names: from the label. The same parameter under the same label is one property for all versions; other parameters with a label
        // that is taken get their number added, which stays the same when the database changes.
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in all)
        {
            var name = Identifier(x.Label, "Parameter" + x.Parameter);
            if (name.Length > 60) name = name[..60];
            if (Reserved.Contains(name) || name.Equals(d.Class + "Settings", StringComparison.OrdinalIgnoreCase)) name += "Setting";
            if (names.TryGetValue(name, out var key) && key != x.Key) name += $"_{x.Parameter}{(x.Mask is { } m ? $"_{m:X}" : "")}{(x.Endpoint > 0 ? $"_E{x.Endpoint}" : "")}";
            if (names.TryGetValue(name, out key) && key != x.Key) { Problem(d, $"two settings are called {name}"); continue; }
            names[name] = x.Key;
            x.Name = name;
        }
        var groups = all.GroupBy(x => x.Name).ToList();
        var s = new StringBuilder();
        s.Append($"/// <summary>The settings of the {Xml($"{Known(d.Manufacturer)} {Without(d.Manufacturer, Text(d.Json["label"]!, last: true))}")}.</summary>\n");
        s.Append($"public partial class {d.Class}Settings : DeviceSettings\n{{\n    /// <summary>Creates the settings.</summary>\n    public {d.Class}Settings()\n    {{\n");
        foreach (var x in all)
        {
            var product = $"{d.Brand}/{d.Class}";
            var group = _groupOverrides[product]?[x.Name]?.GetValue<string>() ?? _settingGroups.GetValueOrDefault(x.Name)
                ?? throw new InvalidOperationException($"Missing setting group for {product}/{x.Name}");
            var single = groups.First(g => g.Key == x.Name).Count() == 1;
            s.Append($"        {(single ? $"{x.Name} = " : "")}Add(new DeviceSetting(nameof({x.Name}), {x.Address})\n        {{\n            Group = SettingGroups.{group},\n{x.Initializer}        }});\n");
        }
        s.Append("        Customize();\n    }\n\n    partial void Customize();\n\n    /// <inheritdoc/>\n    public override bool IsComplete => true;\n");
        foreach (var g in groups)
        {
            var x = g.First();
            s.Append($"\n    /// <summary>{Xml(Sentence(x.Label))}{(x.Description is { } t ? $" {Xml(Sentence(t))}" : "")}</summary>\n");
            s.Append(g.Count() == 1 ? $"    public DeviceSetting {x.Name} {{ get; }}\n" : $"    public DeviceSetting {x.Name} => Variant(nameof({x.Name}));\n");
        }
        return s.Append("}\n").ToString();
    }

    private IEnumerable<Setting> Parameters(Entry d, JsonNode list, int endpoint)
    {
        foreach (var node in list.AsArray())
        {
            var p = (JsonObject)node!;
            Only(d, p, "setting", "#", "$if", "$purpose", "label", "description", "valueSize", "minValue", "maxValue", "allowed", "defaultValue", "default", "recommendedValue", "unit",
                "unsigned", "readOnly", "writeOnly", "destructive", "hidden", "allowManualEntry", "options");
            var key = ParameterKey().Match(p["#"]!.GetValue<string>());
            if (!key.Success) { Problem(d, $"bad parameter number {p["#"]}"); continue; }
            var parameter = int.Parse(key.Groups[1].Value, CultureInfo.InvariantCulture);
            long? mask = key.Groups[2].Success ? long.Parse(key.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null;
            var when = Condition(d, p);
            var options = p["options"] is JsonArray o ? o.Select(x => (JsonObject)x!).ToList() : [];
            foreach (var x in options) Only(d, x, "option", "label", "value", "$if");

            // An option that not every version has: one setting with it, and then one without.
            var conditions = options.Select(x => Condition(d, x)).OfType<string>().Distinct().ToList();
            if (conditions.Count > 1) Problem(d, $"parameter {parameter} has options with different conditions");
            foreach (var c in conditions) yield return Make($"{(when is null ? "" : $"({when}) && ")}({c})", options);
            yield return Make(when, [.. options.Where(x => x["$if"] is null)]);
            continue;

            Setting Make(string? condition, List<JsonObject> values)
            {
                Count("settings");
                if (condition is not null) Count("settings for some versions");
                var label = Text(p["label"]!);
                var description = p["description"] is { } t ? Text(t) : null;
                var readOnly = Flag("readOnly");
                var s = new StringBuilder();
                void Line(string name, string? value) { if (value is not null) s.Append($"            {name} = {value},\n"); }
                Line("Label", Quote(label));
                Line("Description", description is null ? null : Quote(description));
                Line("Purpose", p["$purpose"] is { } u ? Purpose(d, Text(u)) : null);
                if (p["valueSize"] is null) Problem(d, $"parameter {parameter} has no size");
                Line("Min", Number("minValue"));
                Line("Max", Number("maxValue"));
                if (p["allowed"] is JsonArray allowed)
                {
                    Line("Allowed", $"[{string.Join(", ", allowed.Select(a => a!["value"] is { } v ? $"new({Whole(v)})"
                        : $"new({Whole(a["range"]![0]!)}, {Whole(a["range"]![1]!)}{(a["step"] is { } step ? $", {Whole(step)}" : "")})"))}]");
                }
                Line("Default", Number("defaultValue") ?? Number("default")); // "default" is a slip in one file
                Line("Unit", p["unit"] is { } unit ? Quote(Text(unit)) : null);
                if (readOnly) Line("IsReadOnly", "true");
                if (Flag("writeOnly")) Line("IsWriteOnly", "true");
                if (Flag("hidden")) Line("IsHidden", "true");
                if (Flag("destructive")) Line("IsDestructive", "true");
                // The first label of a value counts.
                var distinct = values.DistinctBy(x => Whole(x["value"]!)).ToList();
                if (distinct.Count > 0) Line("Options", $"new Dictionary<long, string> {{ {string.Join(", ", distinct.Select(x => $"[{Whole(x["value"]!)}] = {Quote(Text(x["label"]!))}"))} }}");
                if (distinct.Count > 0 && !readOnly && p["allowManualEntry"]?.GetValue<bool>() == false) Line("OnlyOptions", "true");
                Line("Recommended", p["recommendedValue"] is { } r ? $"new({Whole(r)}, \"Recommended by zwave-js.\")" : null);
                var more = new List<string>();
                if (Flag("unsigned")) more.Add("IsUnsigned = true");
                if (condition is not null) more.Add($"When = v => {condition}");
                var size = p["valueSize"] is { } bytes ? Whole(bytes) : 1;
                var address = $"new ZWaveParameter({parameter}{(size == 1 ? "" : $", {size}")}{(mask is { } m ? $", BitMask: 0x{m:X}" : "")}{(endpoint > 0 ? $", Endpoint: {endpoint}" : "")}){(more.Count == 0 ? "" : $" {{ {string.Join(", ", more)} }}")}";
                return new Setting($"{endpoint}/{parameter}/{mask}", parameter, mask, endpoint, label, address, s.ToString(), description);
            }

            bool Flag(string name) => p[name]?.GetValue<bool>() == true;
            string? Number(string name) => p[name] is { } v ? $"{Whole(v)}" : null;
        }
    }

    private static readonly Dictionary<string, string> Purposes = new()
    {
        ["state_after_power_failure"] = "StateAfterPowerFailure", ["timer.auto_off"] = "AutoOff", ["timer.auto_on"] = "AutoOn", ["ramp_rate"] = "RampRate",
        ["dimming_duration"] = "DimmingDuration", ["dimming_duration_up"] = "DimmingDurationUp", ["dimming_duration_down"] = "DimmingDurationDown",
        ["minimum_brightness"] = "MinimumBrightness", ["maximum_brightness"] = "MaximumBrightness", ["orientation"] = "Orientation",
        ["motion_sensitivity"] = "MotionSensitivity", ["motion_clear_delay"] = "MotionClearDelay", ["motion_retrigger_interval"] = "MotionRetriggerInterval",
        ["calibration"] = "Calibration", ["overload_protection"] = "OverloadProtection", ["reporting_threshold"] = "ReportingThreshold", ["reporting_interval"] = "ReportingInterval",
    };

    private string Purpose(Entry d, string purpose)
    {
        Count("settings with a purpose");
        if (Purposes.TryGetValue(purpose, out var name)) return $"SettingPurpose.{name}";
        var dot = purpose.IndexOf('.');
        if (dot > 0 && Purposes.TryGetValue(purpose[..dot], out name)) return $"SettingPurpose.{name} + {Quote(purpose[dot..])}";
        Problem(d, $"unknown purpose {purpose}");
        return "\"\"";
    }

    // ── Fixes ────────────────────────────────────────────────────────────────

    private void Compat(Entry d, List<string> constructor, List<string> members, SortedSet<string> usings)
    {
        if (d.Json["compat"] is not { } compat) return;
        Count("devices with fixes");
        // Several: the first one that applies counts.
        var all = (compat is JsonArray a ? a.Select(x => (JsonObject)x!) : [(JsonObject)compat]).Select(c => (Json: c, When: Condition(d, c))).ToList();
        var quirks = all.Select(c => Quirks(d, c.Json, usings)).ToList();
        for (var i = 0; i < all.Count; i++)
        {
            // Not for the versions that an earlier one is for.
            var not = all.Take(i).Select(c => c.When).OfType<string>().Select(w => $"!({w})");
            var when = string.Join(" && ", not.Append(all[i].When is { } w ? (i == 0 ? w : $"({w})") : null).OfType<string>());
            Queries(d, all[i].Json, when.Length == 0 ? null : when, constructor, usings);
        }
        if (quirks.All(q => q.Count == 0)) return;
        static string New(List<string> q) => $"new()\n{{\n    {string.Join(",\n    ", q.Select(l => l.Replace("\n", "\n    ")))},\n}}";
        if (all.Count == 1 && all[0].When is null)
        {
            members.Add($"/// <inheritdoc/>\npublic override DeviceQuirks Quirks {{ get; }} = {New(quirks[0])};");
            return;
        }
        var choice = "DeviceQuirks.None";
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var name = quirks[i].Count == 0 ? "DeviceQuirks.None" : $"Quirks{i + 1}";
            if (quirks[i].Count > 0) members.Add($"private static readonly DeviceQuirks {name} = {New(quirks[i])};");
            choice = all[i].When is { } when ? $"{when.Replace("v.", "Traits.")} ? {name}\n    : {choice}" : name;
        }
        members.Add($"/// <inheritdoc/>\npublic override DeviceQuirks Quirks =>\n    {choice};");
    }

    private List<string> Quirks(Entry d, JsonObject compat, SortedSet<string> usings)
    {
        var q = new List<string>();
        foreach (var (key, value) in compat)
        {
            var v = value!;
            var flag = v is JsonValue j && j.TryGetValue<bool>(out var b) ? b : (bool?)null;
            var text = v is JsonValue t && t.TryGetValue<string>(out var str) ? str : null;
            if (key != "$if") Count($"fix {key}");
            switch (key)
            {
                case "$if" or "overrideQueries" or "queryOnWakeup": break;
                case var _ when NotNeeded.Contains(key): break;
                case "mapBasicSet":
                    if (text is not "report")
                        q.Add($"BasicSet = BasicSetMeaning.{text switch { "event" => "Event", "auto" => "Mapped", "Binary Sensor" => "BinarySensor", _ => Unknown(d, key, v) }}");
                    break;
                case "mapBasicReport":
                    if (text != "auto") q.Add($"BasicReport = BasicReportMeaning.{(flag == false ? "Plain" : text == "Binary Sensor" ? "BinarySensor" : Unknown(d, key, v))}");
                    break;
                case "commandClasses":
                    Only(d, (JsonObject)v, "commandClasses", "add", "remove");
                    if (v["add"] is JsonObject add) q.Add($"AddedClasses =\n[\n    {string.Join(",\n    ", add.SelectMany(c => Added(d, c.Key, (JsonObject)c.Value!)))},\n]");
                    if (v["remove"] is JsonObject remove)
                    {
                        q.Add($"RemovedClasses =\n[\n    {string.Join(",\n    ", remove.Select(c => $"new({Class(d, c.Key)}, {Endpoints(c.Value!["endpoints"]!)})"))},\n]");
                    }
                    usings.Add("CL.DeviceProtocols.Protocols.ZWave.Core");
                    break;
                case "preserveEndpoints": q.Add($"KeptEndpoints = {Endpoints(v)}"); break;
                case "removeEndpoints": q.Add($"RemovedEndpoints = {Endpoints(v)}"); break;
                case "preserveRootApplicationCCValueIDs": Flag("KeepsRootValues"); break;
                case "mapRootReportsToEndpoint": q.Add($"RootReportsEndpoint = {Whole(v)}"); break;
                case "treatDestinationEndpointAsSource": Flag("SwapsEndpoints"); break;
                case "alarmMapping": q.Add($"Alarms =\n[\n    {string.Join(",\n    ", v.AsArray().Select(m => Alarm(d, (JsonObject)m!)))},\n]"); break;
                case "remapNotifications": q.Add($"Notifications =\n[\n    {string.Join(",\n    ", v.AsArray().Select(m => Remap(d, (JsonObject)m!)))},\n]"); break;
                case "forceNotificationIdleReset": Flag("NotificationsNeedReset"); break;
                case "reportTimeout": q.Add($"ReportTimeout = TimeSpan.FromMilliseconds({Whole(v)})"); break;
                case "manualValueRefreshDelayMs": q.Add($"RefreshDelay = TimeSpan.FromMilliseconds({Whole(v)})"); break;
                case "disableAutoRefresh": Flag("NoAutoRefresh"); break;
                case "skipConfigurationNameQuery": Flag("NoParameterNames"); break;
                case "skipConfigurationInfoQuery": Flag("NoParameterInfo"); break;
                case "forceSceneControllerGroupCount": q.Add($"SceneGroups = {Whole(v)}"); break;
                case "disableStrictEntryControlDataValidation": Flag("LooseKeypadData"); break;
                case "useUTCInTimeParametersCC": Flag("ClockIsUtc"); break;
                case "encodeCCsUsingTargetVersion": Flag("NeedsItsOwnVersion"); break;
                case "treatMultilevelSwitchSetAsEvent": Flag("LevelSetIsEvent"); break;
                case "treatSetAsReport":
                    q.Add($"SetsAreReports = [{string.Join(", ", v.AsArray().Select(c => c!.GetValue<string>() switch { "BinarySwitchCCSet" => "CommandClasses.BinarySwitch", "ThermostatModeCCSet" => "CommandClasses.ThermostatMode", _ => Unknown(d, key, c) }))}]");
                    usings.Add("CL.DeviceProtocols.Protocols.ZWave.Core");
                    break;
                case "overrideFloatEncoding":
                    Only(d, (JsonObject)v, key, "precision", "size");
                    q.Add($"Numbers = new(Precision: {v["precision"]?.ToString() ?? "null"}, Size: {v["size"]?.ToString() ?? "null"})");
                    break;
                default: Problem(d, $"unknown fix {key}"); break;
            }

            void Flag(string name) { if (flag == true) q.Add($"{name} = true"); else if (flag is null) Unknown(d, key, v); }
        }
        return q;
    }

    private IEnumerable<string> Added(Entry d, string name, JsonObject info)
    {
        Only(d, info, "added class", "isSupported", "isControlled", "secure", "version", "endpoints");
        var cc = Class(d, name);
        string One(JsonObject o, string endpoint)
        {
            var init = new List<string>();
            if (o["isSupported"]?.GetValue<bool>() != true) init.Add("IsSupported = false");
            if (o["isControlled"]?.GetValue<bool>() == true) init.Add("IsControlled = true");
            if (o["secure"]?.GetValue<bool>() == true) init.Add("IsSecure = true");
            if (o["version"] is { } version) init.Add($"Version = {Whole(version)}");
            return $"new({cc}{(endpoint == "0" ? "" : $", {endpoint}")}){(init.Count == 0 ? "" : $" {{ {string.Join(", ", init)} }}")}";
        }
        if (info.Any(x => x.Key != "endpoints")) yield return One(info, "0");
        if (info["endpoints"] is not JsonObject endpoints) yield break;
        foreach (var (ep, o) in endpoints) yield return One((JsonObject)o!, ep);
    }

    private static string Endpoints(JsonNode v) => v is JsonArray a ? $"new EndpointSet({string.Join(", ", a.Select(e => Whole(e!)))})" : "EndpointSet.All";

    private string Alarm(Entry d, JsonObject m)
    {
        Only(d, m, "alarm mapping", "from", "to");
        var (from, to) = (m["from"]!, m["to"]!);
        string? level = null;
        if (to["eventParameters"] is JsonObject parameters)
        {
            if (parameters.Count == 1 && parameters.First() is { Value: { } what } p && what.ToString() == "alarmLevel") level = p.Key;
            else Problem(d, $"unknown event parameters {parameters.ToJsonString()}");
        }
        return $"new({Whole(from["alarmType"]!)}, {from["alarmLevel"]?.ToString() ?? "null"}, {Whole(to["notificationType"]!)}, {Whole(to["notificationEvent"]!)}{(level is null ? "" : $", LevelIs: {Quote(level)}")})";
    }

    private string Remap(Entry d, JsonObject m)
    {
        Only(d, m, "notification mapping", "from", "to", "idle", "clear");
        static string Ref(JsonNode n) => $"new({Whole(n["notificationType"]!)}, {Whole(n["notificationEvent"]!)})";
        var init = new List<string>();
        if (m["to"] is { } to) init.Add($"Becomes = {Ref(to)}");
        if (m["idle"] is JsonArray idle) init.Add($"Idles = [{string.Join(", ", idle.Select(x => Ref(x!)))}]");
        if (m["clear"] is JsonArray clear) init.Add($"Clears = [{string.Join(", ", clear.Select(x => Ref(x!)))}]");
        return $"new({Ref(m["from"]!)}) {{ {string.Join(", ", init)} }}";
    }

    // Questions that the device answers wrongly or needs at its wake-up.
    private void Queries(Entry d, JsonObject compat, string? when, List<string> constructor, SortedSet<string> usings)
    {
        if (compat["queryOnWakeup"] is JsonArray wakeUp)
        {
            if (when is not null) Problem(d, "queryOnWakeup with a condition");
            usings.Add("CL.DeviceProtocols.Protocols.ZWave.Cc.Management");
            usings.Add("CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized");
            constructor.Add($"ReadAtWakeUp({string.Join(", ", wakeUp.Select(w => w!.ToJsonString() switch
            {
                """["Battery","get"]""" => "BatteryCc.Level()",
                """["Thermostat Setpoint","get",1]""" => "ThermostatSetpointCc.Setpoint(1)",
                var other => Unknown(d, "queryOnWakeup", JsonValue.Create(other)),
            }))});");
        }
        if (compat["overrideQueries"] is not JsonObject queries) return;
        foreach (var (cc, list) in queries)
        {
            foreach (var x in list!.AsArray())
            {
                var o = (JsonObject)x!;
                Only(d, o, "query", "endpoint", "method", "matchArgs", "result", "persistValues", "extendMetadata");
                var endpoint = o["endpoint"] is { } ep ? Whole(ep) : 0;
                var result = o["result"]!;
                var arguments = o["matchArgs"]?.AsArray().Select(a => Whole(a!)).ToList();
                string Numbers(JsonNode n) => string.Join(", ", n.AsArray().Select(v => Whole(v!)));
                void Answer(string get, string report, string? match = null)
                {
                    var test = string.Join(" && ", new[] { match, when?.Replace("v.", "Traits.") is { } w ? (match is null ? w : $"({w})") : null }.OfType<string>());
                    constructor.Add($"Answer<{get}>({(match is null ? "_" : "q")} => {(test.Length == 0 ? report : $"{test} ? {report} : null")}{(endpoint == 0 ? "" : $", {endpoint}")});");
                }
                var specialized = "CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized";
                switch (cc, Text(o["method"]!))
                {
                    case ("Thermostat Setpoint", "getSupportedSetpointTypes"):
                        usings.Add(specialized);
                        // Preset and not answered: old versions are tried out type by type otherwise.
                        constructor.Add($"Preset(ThermostatSetpointCc.SupportedSetpointTypes({(endpoint == 0 ? "" : endpoint)}), (IReadOnlyList<int>)[{Numbers(result)}]{(when is null ? "" : $", v => {when}")});");
                        break;
                    case ("Thermostat Mode", "getSupportedModes"):
                        usings.Add(specialized);
                        Answer("ThermostatModeSupportedGet", $"new ThermostatModeSupportedReport([{Numbers(result)}])");
                        break;
                    case ("Schedule Entry Lock", "getNumSlots"):
                        usings.Add(specialized);
                        Answer("ScheduleEntryLockSupportedGet", $"new ScheduleEntryLockSupportedReport({result["numWeekDaySlots"]}, {result["numYearDaySlots"]}, {result["numDailyRepeatingSlots"]})");
                        break;
                    case ("User Code", "getUsersCount"):
                        usings.Add(specialized);
                        Answer("UserCodeUsersNumberGet", $"new UserCodeUsersNumberReport({result})");
                        break;
                    case ("User Code", "getCapabilities"):
                        usings.Add(specialized);
                        string Yes(string name) => result[name]!.GetValue<bool>() ? "true" : "false";
                        Answer("UserCodeCapabilitiesGet", $$"""
                            new UserCodeCapabilitiesReport
                            {
                                SupportsAdminCode = {{Yes("supportsAdminCode")}},
                                SupportsAdminCodeDeactivation = {{Yes("supportsAdminCodeDeactivation")}},
                                SupportsUserCodeChecksum = {{Yes("supportsUserCodeChecksum")}},
                                SupportsMultipleUserCodeReport = {{Yes("supportsMultipleUserCodeReport")}},
                                SupportsMultipleUserCodeSet = {{Yes("supportsMultipleUserCodeSet")}},
                                SupportedUserIdStatuses = [{{string.Join(", ", result["supportedUserIDStatuses"]!.AsArray().Select(v => $"(UserIdStatus){v}"))}}],
                                SupportedKeypadModes = [{{string.Join(", ", result["supportedKeypadModes"]!.AsArray().Select(v => $"(KeypadMode){v}"))}}],
                                SupportedAsciiChars = {{Quote(Text(result["supportedASCIIChars"]!))}},
                            }
                            """);
                        break;
                    case ("Color Switch", "getSupported"):
                        usings.Add("CL.DeviceProtocols.Protocols.ZWave.Cc.Application");
                        Answer("ColorSwitchSupportedGet", $"new ColorSwitchSupportedReport([{string.Join(", ", result.AsArray().Select(v => $"(ColorComponent){v}"))}])");
                        break;
                    case ("Multilevel Sensor", "getSupportedScales"):
                        usings.Add("CL.DeviceProtocols.Protocols.ZWave.Cc.Application");
                        Answer("MultilevelSensorGetSupportedScale", $"new MultilevelSensorSupportedScaleReport({arguments![0]}, [{Numbers(result)}])", $"q.SensorType == {arguments[0]}");
                        break;
                    case ("Multi Channel", "getEndpointCountV1"):
                        usings.Add("CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation");
                        Answer("MultiChannelGetV1", $"new MultiChannelReportV1(q.RequestedCc, {result})", $"(byte)q.RequestedCc == {arguments![0]}");
                        break;
                    case ("Multi Channel", "findEndpoints"):
                        usings.Add("CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation");
                        Answer("MultiChannelEndPointFind", $"new MultiChannelEndPointFindReport(0, 0xFF, 0xFF, [{Numbers(result)}])");
                        break;
                    case var (c, method): Problem(d, $"unknown query {c}.{method}"); break;
                }
                if (o["extendMetadata"] is not JsonObject metadata) continue;
                foreach (var (value, m) in metadata)
                {
                    Only(d, (JsonObject)m!, "metadata", "min", "max", "states");
                    var id = (cc, value) switch
                    {
                        ("Thermostat Setpoint", "setpoint(1)") => $"ThermostatSetpointCc.Setpoint(1{(endpoint == 0 ? "" : $", {endpoint}")})",
                        ("Thermostat Mode", "thermostatMode") => $"ThermostatModeCc.Mode({(endpoint == 0 ? "" : endpoint)})",
                        _ => Unknown(d, "extendMetadata", JsonValue.Create(value)),
                    };
                    var change = new List<string>();
                    if (m!["min"] is { } lo) change.Add($"Min = {lo}");
                    if (m["max"] is { } hi) change.Add($"Max = {hi}");
                    if (m["states"] is JsonObject states) change.Add($"States = new Dictionary<long, string> {{ {string.Join(", ", states.Select(s => $"[{s.Key}] = {Quote(Text(s.Value!))}"))} }}");
                    constructor.Add($"Describe({id}, m => m with {{ {string.Join(", ", change)} }});");
                }
            }
        }
    }

    // ── Lists ────────────────────────────────────────────────────────────────

    private static string Brand(string brand, List<string> classes) => $$"""
        // <auto-generated>Written by the tools of this library.</auto-generated>
        #nullable enable
        namespace CL.DeviceProtocols.Catalog.{{brand}};

        /// <summary>The devices of {{brand}}, whatever protocol they speak.</summary>
        public static class {{brand}}Devices
        {
            /// <summary>All of them.</summary>
            public static IReadOnlyList<DeviceEntry> All { get; } =
            [
                {{string.Join(",\n        ", classes.Select(c => $"{c}.Entry"))}},
            ];
        }

        """;

    private static string All(List<string> brands) => $$"""
        // <auto-generated>Written by the tools of this library.</auto-generated>
        #nullable enable
        namespace CL.DeviceProtocols.Catalog;

        public static partial class Catalog
        {
            private static IReadOnlyList<DeviceEntry> LoadAll() =>
            [
                {{string.Join(",\n        ", brands.Select(b => $".. {b}.{b}Devices.All"))}},
            ];
        }

        """;

    // A manufacturer once, also when only its form of company is written in two ways.
    private readonly Dictionary<string, string> _vendorNames = new(StringComparer.OrdinalIgnoreCase);
    private string VendorName(string manufacturer) => _vendorNames.TryGetValue(manufacturer, out var known) ? known : _vendorNames[manufacturer] = Identifier(manufacturer, "Unknown") is var id && char.IsLetter(id[0]) ? id : "Brand" + Identifier(manufacturer, "Unknown").TrimStart('_');

    // The one way to write each manufacturer, and its links.
    private readonly SortedDictionary<string, (string Name, JsonObject? Links)> _vendors = new(StringComparer.Ordinal);
    private string Known(string manufacturer) => _vendors[VendorName(manufacturer)].Name;

    // "Zooz Zooz ZEN21" is "Zooz ZEN21".
    private static string Without(string manufacturer, string label) =>
        label.StartsWith(manufacturer + " ", StringComparison.OrdinalIgnoreCase) ? label[(manufacturer.Length + 1)..] : label;

    private void ReadVendors(IEnumerable<string> manufacturers)
    {
        var known = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(tools, "vendors.json")))!;
        // Those without a product in the database are only there for classes written by hand.
        foreach (var g in manufacturers.Concat(known.Select(k => k.Key)).Distinct(StringComparer.Ordinal).GroupBy(VendorName, StringComparer.OrdinalIgnoreCase))
        {
            var name = g.FirstOrDefault(known.ContainsKey) ?? g.First();
            _vendors[g.Key] = (name, known[name] as JsonObject);
        }
    }

    private string VendorList()
    {
        var s = new StringBuilder("""
            // <auto-generated>Written by tools/Generate.cs. Websites are in tools/vendors.json.</auto-generated>
            #nullable enable
            namespace CL.DeviceProtocols.Catalog;

            /// <summary>The manufacturers.</summary>
            public static partial class Vendors
            {

            """);
        foreach (var (property, (name, known)) in _vendors)
        {
            var links = new List<string>();
            foreach (var (key, value) in known ?? [])
            {
                if (key is "homepage" or "support") links.Add($"{char.ToUpperInvariant(key[0])}{key[1..]} = {Quote(value!.GetValue<string>())}");
                else Problem(null, $"vendors.json: unknown property {key} of {name}");
            }
            s.Append($"    /// <summary>{Xml(name)}.</summary>\n    public static Vendor {property} {{ get; }} = new({Quote(name)}){(links.Count == 0 ? "" : $" {{ {string.Join(", ", links)} }}")};\n\n");
        }
        return s.ToString().TrimEnd() + "\n}\n";
    }

    // Classes written by hand: an Entry in a file that is not generated.
    private List<(string Brand, string Class, List<(int, int, int)> Ids, string Id)> OwnDevices() =>
    [
        .. Directory.EnumerateFiles(Path.Combine(tools, "../src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.EndsWith(".g.cs", StringComparison.Ordinal))
            .Select(f => (Path: Path.GetRelativePath(Path.Combine(tools, "../src"), f).Replace('\\', '/').Split('/'), Text: File.ReadAllText(f)))
            .Where(f => f.Path.Length == 3 && f.Text.Contains("DeviceEntry Entry", StringComparison.Ordinal))
            .Select(f => (f.Path[0], f.Path[1], ProductIds().Matches(f.Text).Select(m => (Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16), Convert.ToInt32(m.Groups[3].Value, 16))).ToList(), OwnId().Match(f.Text).Groups[1].Value)),
    ];

    // ── zwave-js files ───────────────────────────────────────────────────────

    private string Source(string path) => Path.GetRelativePath(_root, path).Replace('\\', '/');

    private JsonNode Load(string path)
    {
        path = Path.GetFullPath(path);
        if (_files.TryGetValue(path, out var known)) return known;
        var raw = JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        return _files[path] = Resolve(raw, path, raw);
    }

    /// <summary>Replaces every "$import" with what it points to; the properties next to it win.</summary>
    private JsonNode Resolve(JsonNode node, string path, JsonNode file)
    {
        switch (node)
        {
            case JsonObject o:
                var result = new JsonObject();
                foreach (var (key, value) in o)
                {
                    if (key == "$import")
                    {
                        foreach (var (k, v) in Import(value!.GetValue<string>(), path, file)) result[k] = v?.DeepClone();
                    }
                    else result[key] = value is null ? null : Resolve(value, path, file);
                }
                return result;
            case JsonArray a:
                return new JsonArray([.. a.Select(v => v is null ? null : Resolve(v, path, file))]);
            default:
                return node.DeepClone();
        }
    }

    private JsonObject Import(string specifier, string path, JsonNode file)
    {
        var parts = specifier.Split('#', 2);
        var target = parts[0] switch
        {
            "" => path,
            ['~', '/', ..] => Path.Combine(_root, parts[0][2..]),
            var relative => Path.Combine(Path.GetDirectoryName(path)!, relative),
        };
        var node = parts[0].Length == 0 ? file : RawFile(target);
        foreach (var part in parts.Length > 1 ? parts[1].Split('/', StringSplitOptions.RemoveEmptyEntries) : [])
        {
            // In a list of settings: the one with this number, without the number.
            if (node is JsonArray a && a.OfType<JsonObject>().FirstOrDefault(x => x["#"]?.GetValue<string>() == part) is { } item)
            {
                var copy = (JsonObject)item.DeepClone();
                copy.Remove("#");
                node = copy;
            }
            else node = (node is JsonObject o ? o[part] : null) ?? throw new InvalidDataException($"{Source(path)}: {specifier} does not exist");
        }
        return (JsonObject)Resolve(node, target, parts[0].Length == 0 ? file : RawFile(target));
    }

    private readonly Dictionary<string, JsonNode> _raw = [];
    private JsonNode RawFile(string path)
    {
        path = Path.GetFullPath(path);
        if (!_raw.TryGetValue(path, out var node))
            _raw[path] = node = JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        return node;
    }

    // "firmwareVersion >= 1.10 && productId === 0x0001" as C#, about the DeviceTraits v; null without a condition.
    private string? Condition(Entry d, JsonObject o)
    {
        if (o["$if"] is not { } condition) return null;
        var text = condition.GetValue<string>();
        var code = Comparison().Replace(text, m =>
        {
            var (what, op, value) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
            if (what is "productType" or "productId" && op == "===") return $"v.Has{char.ToUpperInvariant(what[0])}{what[1..]}({value})";
            var subject = what switch { "firmwareVersion" => "Firmware", "sdkVersion" => "Sdk", _ => null };
            var method = op switch { ">=" => "AtLeast", ">" => "Above", "<=" => "AtMost", "<" => "Below", "===" => "Is", "!==" => "IsNot", _ => null };
            return subject is null || method is null ? "?" : $"v.{subject}{method}({VersionArguments(value)})";
        });
        if (!Clean().IsMatch(code)) Problem(d, $"unknown condition {text}");
        return code;
    }

    private static string VersionArguments(string version) => string.Join(", ", version.Split('.').Select(p => int.Parse(p, CultureInfo.InvariantCulture)));

    private static (string? Min, string? Max) Firmware(JsonObject json)
    {
        var (min, max) = (Text(json["firmwareVersion"]!["min"]!), Text(json["firmwareVersion"]!["max"]!));
        return (min == "0.0" ? null : min, max == "255.255" ? null : max);
    }

    // A text that differs between versions, as an expression.
    private string Conditional(JsonNode node)
    {
        if (node is not JsonArray variants) return Quote(Text(node));
        var result = "";
        foreach (var v in variants)
        {
            if (v is JsonObject o && Condition(null!, o) is { } when) result += $"{when.Replace("v.", "Traits.")} ? {Quote(Text(o["value"]!))} : ";
            else return result + Quote(Text(v is JsonObject x ? x["value"]! : v!));
        }
        // None applies: the last one is better than nothing.
        return result + Quote(Text(variants[^1]!["value"]!));
    }

    private void Only(Entry d, JsonObject o, string what, params string[] known)
    {
        foreach (var (key, _) in o) if (!known.Contains(key)) Problem(d, $"unknown property {key} of a {what}");
    }

    private string Unknown(Entry d, string what, JsonNode? value)
    {
        Problem(d, $"unknown {what}: {value?.ToJsonString()}");
        return "?";
    }

    private void Problem(Entry? d, string what) => _problems.Add($"{d?.Source}: {what}");
    private void Count(string what) => _counts[what] = _counts.GetValueOrDefault(what) + 1;

    private void ReadCommandClasses()
    {
        var code = File.ReadAllText(Path.Combine(tools, "../../CL.DeviceProtocols/src/Protocols/ZWave/Core/CommandClasses.cs"));
        foreach (Match m in EnumMember().Matches(code))
        {
            _commandClasses[m.Groups[1].Value] = m.Groups[1].Value;
            _commandClasses["0x" + Convert.ToInt32(m.Groups[2].Value, 16).ToString("x2", CultureInfo.InvariantCulture)] = m.Groups[1].Value;
        }
    }

    private string Class(Entry d, string name)
    {
        var key = name.StartsWith("0x", StringComparison.Ordinal) ? name.ToLowerInvariant() : NotAlphanumeric().Replace(name, "");
        return $"CommandClasses.{_commandClasses.GetValueOrDefault(key) ?? Unknown(d, "command class", JsonValue.Create(name))}";
    }

    // ── Names and texts ──────────────────────────────────────────────────────

    private static int Hex(JsonNode node) => Convert.ToInt32(node.GetValue<string>(), 16);
    private static long Whole(JsonNode node) => checked((long)node.GetValue<decimal>()) is var n && n == node.GetValue<decimal>() ? n : throw new InvalidDataException($"{node} is not a whole number");

    // A text; of one that differs between versions, the one for the others (last) or the first.
    private static string Text(JsonNode node, bool last = false) => node switch
    {
        JsonArray a => Text(a[last ? ^1 : 0]!),
        JsonObject o => Text(o["value"]!),
        _ => node.GetValue<string>().Trim(),
    };

    private static string Sentence(string text) => WhiteSpace().Replace(text, " ").Trim() is var t && t.Length > 0 && char.IsLetterOrDigit(t[^1]) ? t + "." : t;
    private static string Xml(string text) => WhiteSpace().Replace(text, " ").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    private static string Slug(string text) => NotSlug().Replace(text.ToLowerInvariant(), "-").Trim('-');

    private static string BrandOf(string manufacturer)
    {
        var name = manufacturer;
        for (var before = ""; before != name;) { before = name; name = CompanyForm().Replace(name, ""); }
        var id = Identifier(name.Length == 0 ? manufacturer : name, "Unknown");
        if (char.IsDigit(id[0]) || id[0] == '_') id = "Brand" + id.TrimStart('_');
        return id;
    }

    private static string ClassName(Entry d)
    {
        var name = Identifier(Text(d.Json["label"]!, last: true), "Device");
        if (name.Length > 40) name = name[..40];
        // Not a digit first, and not the name of something else.
        return name[0] == '_' || name.Equals(d.Brand, StringComparison.OrdinalIgnoreCase) || name is "Device" or "Views" ? "Model" + name.TrimStart('_') : name;
    }

    private static string Identifier(string text, string otherwise)
    {
        // "+5 °C" and "-5 °C" are different things.
        text = SignedNumber().Replace(text, m => $" {(m.Groups[1].Value == "-" ? "Minus" : "Plus")} {m.Groups[2].Value}").Replace("%", " Percent ");
        var s = new StringBuilder();
        foreach (Match m in Word().Matches(text.Normalize(NormalizationForm.FormD)))
        {
            var word = char.ToUpperInvariant(m.Value[0]) + m.Value[1..];
            if (s.Length > 0 && char.IsDigit(s[^1]) && char.IsDigit(word[0])) s.Append('_'); // "1 2" is not "12"
            s.Append(word);
        }
        if (s.Length == 0) return otherwise;
        return char.IsDigit(s[0]) ? "_" + s : s.ToString();
    }

    private static string Quote(string text)
    {
        var s = new StringBuilder("\"");
        foreach (var c in text)
        {
            s.Append(c switch
            {
                '"' => "\\\"", '\\' => "\\\\", '\n' => "\\n", '\r' => "", '\t' => " ",
                _ when char.IsControl(c) || c is '\u2028' or '\u2029' or '\u0085' => $"\\u{(int)c:X4}",
                _ => c.ToString(),
            });
        }
        return s.Append('"').ToString();
    }

    [GeneratedRegex(@"^(\d+)(?:\[0x([0-9a-fA-F]+)\])?$")] private static partial Regex ParameterKey();
    [GeneratedRegex(@"(\w+)\s*(>=|<=|===|!==|>|<)\s*(0x[0-9a-fA-F]+|[\d.]+)")] private static partial Regex Comparison();
    [GeneratedRegex(@"^(?:v\.\w+\([\w, ]+\)|&&|\|\||[()\s])+$")] private static partial Regex Clean();
    [GeneratedRegex(@"^\s*(\w+)\s*=\s*0x([0-9a-fA-F]+)", RegexOptions.Multiline)] private static partial Regex EnumMember();
    [GeneratedRegex(@"new\(0x([0-9a-fA-F]+), 0x([0-9a-fA-F]+), 0x([0-9a-fA-F]+)\)")] private static partial Regex ProductIds();
    [GeneratedRegex(@"DeviceEntry Entry \{ get; \} = new\(""([^""]+)""")] private static partial Regex OwnId();
    [GeneratedRegex(@"[^A-Za-z0-9]")] private static partial Regex NotAlphanumeric();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NotSlug();
    [GeneratedRegex(@"[A-Za-z0-9]+")] private static partial Regex Word();
    [GeneratedRegex(@"(?<![\w)])([+-])(\d)")] private static partial Regex SignedNumber();
    [GeneratedRegex(@"\s+")] private static partial Regex WhiteSpace();
    [GeneratedRegex(@"(?<=.)(?:Technology|Technologies)$", RegexOptions.IgnoreCase)] private static partial Regex TechnologyForm();
    [GeneratedRegex(@"\n[ ]+(?=\n)")] private static partial Regex EmptyIndent();
    [GeneratedRegex(@"[\s,.]+(?:Co|Ltd|Limited|Inc|Corp|Corporation|GmbH|LLC|B\.?V|S\.?A|S\.?R\.?L|A/S|AS|AB|AG|Pty|PLC|KG|& Co)\.?\s*$", RegexOptions.IgnoreCase)] private static partial Regex CompanyForm();
}
