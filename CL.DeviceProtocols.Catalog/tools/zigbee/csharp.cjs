// How clusters of zigbee-herdsman look in C#. Used by clusters.cjs and devices.cjs.
"use strict";

// Numbers of DataType and BuffaloZclDataType to the names of ZclType.
const types = {
    0: "None", 8: "Data8", 9: "Data16", 10: "Data24", 11: "Data32", 12: "Data40", 13: "Data48", 14: "Data56", 15: "Data64", 16: "Boolean",
    24: "Bitmap8", 25: "Bitmap16", 26: "Bitmap24", 27: "Bitmap32", 28: "Bitmap40", 29: "Bitmap48", 30: "Bitmap56", 31: "Bitmap64",
    32: "UInt8", 33: "UInt16", 34: "UInt24", 35: "UInt32", 36: "UInt40", 37: "UInt48", 38: "UInt56", 39: "UInt64",
    40: "Int8", 41: "Int16", 42: "Int24", 43: "Int32", 44: "Int40", 45: "Int48", 46: "Int56", 47: "Int64", 48: "Enum8", 49: "Enum16",
    56: "Half", 57: "Single", 58: "Double", 65: "OctetString", 66: "String", 67: "LongOctetString", 68: "LongString", 72: "Array", 76: "Struct", 80: "Set", 81: "Bag",
    224: "TimeOfDay", 225: "Date", 226: "Utc", 232: "ClusterId", 233: "AttributeId", 234: "BacnetOid", 240: "IeeeAddress", 241: "SecurityKey", 255: "Unknown",
    1000: "Rest", // the type stands in another parameter; only structured writes have that
    1001: "UInt8List", 1002: "UInt16List", 1003: "UInt24List", 1004: "UInt32List", 1005: "ZoneInfoList", 1006: "ExtensionFields", 1007: "ThermostatTransitions", 1008: "Rest",
    1009: "GreenPowerFrame", 1010: "StructuredSelector", 1011: "TuyaDatapoints", 1012: "MiboxerZones", 1013: "UInt24BigEndian", 1014: "XiaomiStruct",
};
// The numbers that mean "no value".
const invalid = {
    32: 255, 33: 65535, 34: 16777215, 35: 4294967295, 36: 1099511627775, 37: 281474976710655, 40: -128, 41: -32768, 42: -8388608, 43: -2147483648, 48: 255, 49: 65535,
};

// With "using T = ZclType; using P = ZclParameter;" in the file.
const type = (t) => (types[t] ? `T.${types[t]}` : fail(`unknown type ${t}`));
const fail = (what) => { throw new Error(what); };
const hex = (n, digits) => `0x${n.toString(16).toUpperCase().padStart(digits, "0")}`;
const text = (s) => `"${String(s).replaceAll("\\", "\\\\").replaceAll('"', '\\"').replaceAll("\r", "").replaceAll("\n", "\\n").replaceAll("\t", " ").replaceAll("\0", "")}"`;
function pascal(name) {
    let s = String(name).normalize("NFKD").replace(/[^A-Za-z0-9]+(.)?/g, (_, c) => (c ?? "").toUpperCase());
    s = s.charAt(0).toUpperCase() + s.slice(1);
    return /^[0-9]/.test(s) || s === "" ? `_${s}` : s;
}

// "As before" is 255 or 65535 in these, though the table does not say so.
const keepsAll = new Set(["startUpCurrentLevel", "startUpColorTemperature", "onLevel", "startUpOnOff"]);

function attribute(a) {
    const bad = invalid[a.type];
    const real = bad !== undefined && (a.max === bad || a.min === bad || a.default === bad || (a.special && String(bad) in a.special));
    // "max: 0xff" only says what fits in one byte; the value still means "not known".
    const keeps = keepsAll.has(a.name) || real && !(a.max === bad && a.default !== bad && !(a.special && String(bad) in a.special) && a.type >= 32 && a.type <= 39);
    return `new(${hex(a.ID, 4)}, ${text(a.name)}, ${type(a.type)}${a.manufacturerCode !== undefined ? `, ${hex(a.manufacturerCode, 4)}` : ""})${keeps ? " { HasNoInvalid = true }" : ""}`;
}

function condition(list) {
    if (!list?.length) return null;
    const [c, ...rest] = list;
    const and = condition(rest);
    const named = [c.reversed ? "Not: true" : null, and ? `And: ${and}` : null].filter(Boolean);
    const make = (...first) => `new(${[...first, ...named].join(", ")})`;
    switch (c.type) {
        case "minimumRemainingBufferBytes": return make("ZclConditionKind.BytesLeft", "null", c.value);
        case "bitMaskSet": return make("ZclConditionKind.BitsSet", text(c.param), c.mask);
        case "bitFieldEnum": return make("ZclConditionKind.BitsEqual", text(c.param), c.value, c.offset, c.size);
        case "fieldEquals": return make("ZclConditionKind.Equal", text(c.field), c.value);
        case "fieldGT": return make("ZclConditionKind.Greater", text(c.field), c.value);
        default: return fail(`unknown condition ${c.type}`);
    }
}

function command(c) {
    const parameters = (c.parameters ?? []).map((p) => { const when = condition(p.conditions); return `new P(${text(p.name)}, ${type(p.type)}${when ? `, ${when}` : ""})`; });
    return `new(${hex(c.ID, 2)}, ${text(c.name)}${parameters.length ? `, ${parameters.join(", ")}` : ""})${c.response !== undefined ? ` { Response = ${hex(c.response, 2)} }` : ""}`;
}

module.exports = { attribute, command, condition, fail, hex, pascal, text, type, types, invalid };
