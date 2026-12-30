// The lists of products and manufacturers, for the products of every protocol. They are made from the files that are there, so it does not matter which generator ran last:
//
//   node CL.DeviceProtocols.Catalog/tools/zigbee/lists.cjs
"use strict";
const fs = require("node:fs"), path = require("node:path");
const src = path.join(__dirname, "../../src");

// The same rules as in ../Generate.cs, so that both use the same folders.
function identifier(name, otherwise) {
    const words = String(name).normalize("NFD").replace(/(^|[\s(/])([+-])(\d)/g, (_, a, sign, n) => `${a} ${sign === "-" ? "Minus" : "Plus"} ${n}`).replaceAll("%", " Percent ").replace(/[\u0300-\u036f]/g, "").match(/[A-Za-z0-9]+/g) ?? [];
    let s = "";
    for (const w of words) { const word = w.charAt(0).toUpperCase() + w.slice(1); if (/\d$/.test(s) && /^\d/.test(word)) s += "_"; s += word; }
    return s === "" ? otherwise : /^\d/.test(s) ? `_${s}` : s;
}
const slug = (s) => String(s).toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "");
const company = /[\s,.]+(gmbh|co|kg|ltd|limited|inc|llc|corp|corporation|company|ag|a\/s|ab|bv|b\.v|s\.a|srl|s\.r\.l|spa|s\.p\.a|sas|oy)\.?$/i;
function brandOf(vendor) {
    let name = String(vendor).trim();
    for (let before = ""; before !== name;) { before = name; name = name.replace(company, "").trim(); }
    const id = identifier(name || vendor, "Unknown");
    return /^[\d_]/.test(id) ? `Brand${id.replace(/^_/, "")}` : id;
}

const read = (f) => fs.readFileSync(f, "utf8").replaceAll("\r\n", "\n");
function save(f, code) { if (!fs.existsSync(f) || read(f) !== code) fs.writeFileSync(f, code); }

/** Finds names for classes and IDs that are free. Files with some endings do not count: they are about to be written again. */
function namesOf(except) {
    const usedClasses = new Map(), usedIds = new Set();
    for (const brand of fs.readdirSync(src, { withFileTypes: true }).filter((x) => x.isDirectory()))
        for (const cls of fs.readdirSync(path.join(src, brand.name), { withFileTypes: true }).filter((x) => x.isDirectory()))
            for (const f of fs.readdirSync(path.join(src, brand.name, cls.name)).filter((f) => f.endsWith(".cs") && !except.some((e) => f.endsWith(e)))) {
                const code = read(path.join(src, brand.name, cls.name, f));
                if (!code.includes("DeviceEntry Entry")) continue;
                if (!usedClasses.has(brand.name)) usedClasses.set(brand.name, new Set());
                usedClasses.get(brand.name).add(cls.name.toLowerCase());
                const id = /Entry \{ get; \} = new\("([^"]+)"/.exec(code);
                if (id) usedIds.add(id[1]);
            }
    function classFor(brand, model) {
        if (!usedClasses.has(brand)) usedClasses.set(brand, new Set());
        const used = usedClasses.get(brand);
        let n = identifier(model, "Device").slice(0, 48).replace(/_+$/, "");
        if (/^[\d_]/.test(n) || n.toLowerCase() === brand.toLowerCase() || ["device", "views", "shared"].includes(n.toLowerCase())) n = `Model${n.replace(/^_/, "")}`;
        let name = n;
        for (let i = 2; used.has(name.toLowerCase()); i++) name = `${n}_${i}`;
        used.add(name.toLowerCase());
        return name;
    }
    function idFor(brand, model) { const base = `${slug(brand)}/${slug(model) || "device"}`; let id = base; for (let i = 2; usedIds.has(id); i++) id = `${base}-${i}`; usedIds.add(id); return id; }
    return { usedClasses, usedIds, classFor, idFor };
}

/** The brands and the entries in "Vendors" for some manufacturers. New ones are written to a file of their own. */
function vendorsOf(names, file = "Vendors.zigbee.g.cs", others = ["Vendors.g.cs"]) {
    const there = [...others.map((o) => read(path.join(src, o))).join("\n").matchAll(/public static Vendor (\w+) \{ get; \} = new\("((?:[^"\\]|\\.)*)"/g)].map((m) => ({ property: m[1], name: m[2] }));
    const byBrand = new Map(there.map((v) => [brandOf(v.name).toLowerCase(), v]));
    const folders = new Map(fs.readdirSync(src, { withFileTypes: true }).filter((d) => d.isDirectory()).map((d) => [d.name.toLowerCase(), d.name]));
    const vendors = new Map(), brands = new Map(), shown = new Map(), more = new Map(), taken = new Set(there.map((v) => v.property.toLowerCase()));
    for (const name of [...names].sort()) {
        const brand = brandOf(name), key = brand.toLowerCase();
        if (!folders.has(key)) folders.set(key, brand);
        brands.set(name, folders.get(key));
        let v = byBrand.get(key);
        if (!v) { let property = brand; while (taken.has(property.toLowerCase())) property += "Zigbee"; taken.add(property.toLowerCase()); v = { property, name: name.trim() }; byBrand.set(key, v); more.set(property, v); }
        vendors.set(name, v.property); shown.set(name, v.name);
    }
    const q = (s) => `"${s.replaceAll("\\", "\\\\").replaceAll('"', '\\"')}"`, x = (s) => s.replaceAll("&", "&amp;").replaceAll("<", "&lt;");
    save(path.join(src, file), `// <auto-generated>Written by the tools in tools/zigbee.</auto-generated>
#nullable enable
namespace CL.DeviceProtocols.Catalog;

public static partial class Vendors
{
${[...more.values()].sort((a, b) => (a.property < b.property ? -1 : 1)).map((v) => `    /// <summary>${x(v.name)}.</summary>\n    public static Vendor ${v.property} { get; } = new(${q(v.name)});`).join("\n\n")}
}
`);
    return { vendors, brands, vendorName: (n) => shown.get(n) };
}

/** Writes "<Brand>Devices.g.cs" for every brand, and "Catalog.g.cs". */
function writeLists() {
    const brands = [];
    const byName = (a, b) => (a < b ? -1 : a > b ? 1 : 0);
    for (const brand of fs.readdirSync(src, { withFileTypes: true }).filter((d) => d.isDirectory()).map((d) => d.name).sort(byName)) {
        const classes = fs.readdirSync(path.join(src, brand), { withFileTypes: true }).filter((d) => d.isDirectory()).map((d) => d.name)
            .filter((c) => fs.readdirSync(path.join(src, brand, c)).some((f) => f.endsWith(".cs") && /DeviceEntry Entry \{/.test(read(path.join(src, brand, c, f))))).sort(byName);
        const f = path.join(src, brand, `${brand}Devices.g.cs`);
        if (classes.length === 0) { if (fs.existsSync(f)) fs.unlinkSync(f); if (fs.readdirSync(path.join(src, brand)).length === 0) fs.rmdirSync(path.join(src, brand)); continue; }
        brands.push(brand);
        save(f, `// <auto-generated>Written by the tools of this library.</auto-generated>
#nullable enable
namespace CL.DeviceProtocols.Catalog.${brand};

/// <summary>The devices of ${brand}, whatever protocol they speak.</summary>
public static class ${brand}Devices
{
    /// <summary>All of them.</summary>
    public static IReadOnlyList<DeviceEntry> All { get; } =
    [
${classes.map((c) => `        ${c}.Entry,`).join("\n")}
    ];
}
`);
    }
    save(path.join(src, "Catalog.g.cs"), `// <auto-generated>Written by the tools of this library.</auto-generated>
#nullable enable
namespace CL.DeviceProtocols.Catalog;

public static partial class Catalog
{
    private static IReadOnlyList<DeviceEntry> LoadAll() =>
    [
${brands.map((b) => `        .. ${b}.${b}Devices.All,`).join("\n")}
    ];
}
`);
}

module.exports = { namesOf, identifier, slug, brandOf, vendorsOf, writeLists };
if (require.main === module) writeLists();
