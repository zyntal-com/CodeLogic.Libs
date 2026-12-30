// Writes zstack-vectors.json: what zigbee-herdsman does with a stick of Texas Instruments. ZStackVectorTests compares the C# port with it:
// - "restores": the memory of a stick after herdsman restored a backup into it, for the three ways in which memory can be laid out, and the backup that it reads from that again;
// - "commands": the frames that herdsman sends, by name;
// - "zdo": the frames for requests to device objects;
// - "received": frames from a stick, with what herdsman reads from them.
//
//   node gen-zstack-vectors.mjs <folder with node_modules/zigbee-herdsman> [output]
//
// The empty memories and the backup are those of herdsman's own tests (test/adapter/z-stack/adapter.test.ts, v11.4.2); they come from real sticks.
import fs from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";

const [, , tools, output = "zstack-vectors.json"] = process.argv;
const require = createRequire(path.resolve(tools, "package.json"));
const herdsman = path.join(path.resolve(tools), "node_modules/zigbee-herdsman");
const load = (file) => require(path.join(herdsman, "dist", file));
const { AdapterBackup } = load("adapter/z-stack/adapter/adapter-backup.js");
const { AdapterNvMemory } = load("adapter/z-stack/adapter/adapter-nv-memory.js");
const { ZStackAdapter } = load("adapter/z-stack/adapter/zStackAdapter.js");
const { Endpoints } = load("adapter/z-stack/adapter/endpoints.js");
const { Frame } = load("adapter/z-stack/unpi/index.js");
const { ZpiObject } = load("adapter/z-stack/znp/index.js");
const { fromUnifiedBackup, toUnifiedBackup } = load("utils/backup.js");
const Zdo = load("zspec/zdo/index.js");
load("utils/logger.js").setLogger({ debug() {}, info() {}, warning() {}, error() {} });
const hex = (b) => Buffer.from(b).toString("hex");
const bytes = (h) => Buffer.from(h, "hex");

// ── Memories ────────────────────────────────────────────────────────────────

const row = (first, count, value) => Object.fromEntries(Array.from({ length: count }, (_, i) => [first + i, value]));
const table = (id, count, value) => Object.fromEntries(Array.from({ length: count }, (_, i) => [`${id}:${i}`, value]));
const nibAligned = "fb050279147900640000000105018f000700020d1e0000001500000000000000000000007b000800000020000f0f0400010000000100000000779fd609004b1200010000000000000000000000000000000000000000000000000000000000000000000000003c0c0001780a0100000006020000";
const nibPacked = "fb050279147900640000000105018f0700020d1e000015000000000000000000007b0008000020000f0f0400010000000100000000779fd609004b1200010000000000000000000000000000000000000000000000000000000000000000000000003c0c0001780a010000060200";
const common = { 98: "00".repeat(16), 99: "00", 58: "00".repeat(18), 59: "00".repeat(18), 132: "00080000" };
const memories = {
	"3.x.0": {
		product: 1, items: { ...common, 130: "00".repeat(24), 33: nibAligned, 76: `0000${"feff00000000".repeat(16)}` },
		tables: { ...table(1, 16, "00ff00000000000000000000"), ...table(7, 4, "00".repeat(12)), ...table(4, 16, "00".repeat(20)), ...table(6, 16, "00".repeat(24)) },
	},
	"3.0.x aligned": {
		product: 2, tables: {},
		items: { ...common, 130: "00".repeat(24), 33: nibAligned, 35: "00ff00000000000000000000".repeat(16), 76: `0000${"feff00000000".repeat(16)}`, ...row(117, 4, "00".repeat(12)), ...row(273, 16, "00".repeat(20)), ...row(513, 16, "00".repeat(24)) },
	},
	"3.0.x packed": {
		product: 2, tables: {},
		items: { ...common, 58: "00".repeat(17), 59: "00".repeat(17), 130: "00".repeat(21), 33: nibPacked, 35: "00".repeat(176), 76: `0000${"feff000000".repeat(16)}`, ...row(117, 4, "00".repeat(12)), ...row(273, 16, "00".repeat(19)), ...row(513, 16, "00".repeat(24)) },
	},
};

// A stick that is nothing but its memory.
class Memory {
	constructor(m) { this.product = m.product; this.items = { ...m.items }; this.tables = { ...m.tables }; }
	async request(subsystem, command, p) { return this.requestWithReply(subsystem, command, p); }
	async requestWithReply(_, command, p) {
		const key = `${p.itemid}:${p.subid}`;
		const put = (all, id) => { const now = all[id] ? bytes(all[id]) : Buffer.alloc(p.value.length); Buffer.from(p.value).copy(now, p.offset); all[id] = hex(now); return { status: 0 }; };
		const answers = {
			version: () => ({ product: this.product }),
			getExtAddr: () => ({ extaddress: `0x${hex(bytes(this.items[1] ?? "779fd609004b1200").reverse())}` }),
			osalNvLength: () => ({ length: (this.items[p.id] ?? "").length / 2 }),
			osalNvReadExt: () => ({ status: 0, value: bytes(this.items[p.id]).subarray(p.offset) }),
			osalNvItemInit: () => { this.items[p.id] = hex(p.initvalue); return { status: 9 }; },
			osalNvWriteExt: () => put(this.items, p.id),
			nvLength: () => ({ len: (this.tables[key] ?? "").length / 2 }),
			nvRead: () => ({ status: 0, value: bytes(this.tables[key]) }),
			nvWrite: () => put(this.tables, key),
		};
		return { payload: answers[command]() };
	}
}

const open = {
	metadata: { format: "zigpy/open-coordinator-backup", version: 1, source: "zigbee-herdsman@0.13.65", internal: { date: "2021-03-03T19:15:40.524Z", znpVersion: 2 } },
	stack_specific: { zstack: { tclk_seed: "928a2c479e72a9a53e3b5133fc55021f" } },
	coordinator_ieee: "00124b0009d80ba7", pan_id: "007b", extended_pan_id: "00124b0009d69f77", nwk_update_id: 0, security_level: 5, channel: 21, channel_mask: [21],
	network_key: { key: "01030507090b0d0f00020406080a0c0d", sequence_number: 0, frame_counter: 16754 },
	devices: [
		{ nwk_address: "ddf6", ieee_address: "00124b002226ef87" },
		{ nwk_address: "c2dc", ieee_address: "04cf8cdf3c79455f", link_key: { key: "0e768569dd935d8e7302e74e7629f13f", rx_counter: 0, tx_counter: 275 } },
		{ nwk_address: "740a", ieee_address: "680ae2fffeae5647", link_key: { key: "7c079d02aae015facd7ae9608d4baf56", rx_counter: 0, tx_counter: 275 } },
		{ nwk_address: "19fa", ieee_address: "00158d00024fa79b", link_key: { key: "cea550908aa1529ee90eea3c3bdc26fc", rx_counter: 0, tx_counter: 44 } },
		{ nwk_address: "6182", ieee_address: "00158d00024f4518", link_key: { key: "267e1e31fcd8171f8acf63459effbca5", rx_counter: 0, tx_counter: 44 } },
		{ nwk_address: "4285", ieee_address: "00158d00024f810d", is_child: false, link_key: { key: "55ba1e31fcd8171f9f0b63459effbca5", rx_counter: 0, tx_counter: 44 } },
		{ ieee_address: "00158d00024f810e", is_child: true, link_key: { key: "55ba1e31fcd8171fee0b63459effeea5", rx_counter: 24, tx_counter: 91 } },
	],
};

const restores = {};
for (const [name, start] of Object.entries(memories)) {
	const memory = new Memory(start);
	const nv = new AdapterNvMemory(memory);
	await nv.init();
	const backup = new AdapterBackup(memory, nv, "");
	backup.getStoredBackup = () => undefined;
	await backup.restoreBackup(fromUnifiedBackup(open));
	restores[name] = { product: start.product, before: { items: start.items, tables: start.tables }, after: { items: memory.items, tables: memory.tables }, readAgain: JSON.parse(JSON.stringify(toUnifiedBackup(await backup.createBackup([])))) };
	delete restores[name].readAgain.metadata.internal.date;
}

// ── Frames ──────────────────────────────────────────────────────────────────

const SYS = 1, AF = 4, ZDO = 5, SAPI = 6, UTIL = 7, APP_CNF = 15;
const device = "0x00124b0012345678";
const data = bytes("1001020304");
const frame = (subsystem, command, payload) => hex(ZpiObject.createRequest(subsystem, command, payload).unpiFrame.toBuffer());
const commands = {
	ping: frame(SYS, "ping", {}), version: frame(SYS, "version", {}), address: frame(SYS, "getExtAddr", {}), reset: frame(SYS, "resetReq", { type: 1 }), power: frame(SYS, "stackTune", { operation: 0, value: -5 }),
	deviceInfo: frame(UTIL, "getDeviceInfo", {}), lightOn: frame(UTIL, "ledControl", { ledid: 3, mode: 1 }), networkInfo: frame(ZDO, "extNwkInfo", {}), startup: frame(ZDO, "startupFromApp", { startdelay: 100 }),
	channel: frame(APP_CNF, "bdbSetChannel", { isPrimary: 1, channel: 1 << 21 }), noSecondChannel: frame(APP_CNF, "bdbSetChannel", { isPrimary: 0, channel: 0 }), form: frame(APP_CNF, "bdbStartCommissioning", { mode: 4 }),
	installCode: frame(APP_CNF, "bdbAddInstallCode", { installCodeFormat: 2, ieeeaddr: device, installCode: bytes("000102030405060708090a0b0c0d0e0f") }),
	findGroup: frame(ZDO, "extFindGroup", { endpoint: 242, groupid: 0x0b84 }), addGroup: frame(ZDO, "extAddGroup", { endpoint: 242, groupid: 0x0b84, namelen: 0, groupname: [] }),
	send: frame(AF, "dataRequest", { dstaddr: 0x1234, destendpoint: 3, srcendpoint: 1, clusterid: 6, transid: 1, options: 0, radius: 30, len: data.length, data }),
	sendToGroup: frame(AF, "dataRequestExt", { dstaddrmode: 1, dstaddr: "0x0000000000000abc", destendpoint: 255, dstpanid: 0, srcendpoint: 1, clusterid: 6, transid: 1, options: 0, radius: 30, len: data.length, data }),
	sendToAll: frame(AF, "dataRequestExt", { dstaddrmode: 2, dstaddr: "0x000000000000fffd", destendpoint: 255, dstpanid: 0, srcendpoint: 1, clusterid: 6, transid: 1, options: 0, radius: 30, len: data.length, data }),
	route: frame(ZDO, "extRouteDisc", { dstAddr: 0x1234, options: 0, radius: 30 }),
	findChild: frame(UTIL, "assocGetWithAddress", { extaddr: device, nwkaddr: 0x1234 }), removeChild: frame(UTIL, "assocRemove", { ieeeadr: device }), addChild: frame(UTIL, "assocAdd", { ieeeadr: device, nwkaddr: 0x1234, noderelation: 1 }),
	retrieve: frame(AF, "dataRetrieve", { timestamp: 0x12345678, index: 240, length: 100 }), readKey12: frame(SAPI, "readConfiguration", { configid: 98 }),
};
for (const e of Endpoints) commands[`register${e.endpoint}`] = frame(AF, "register", e);

const adapter = new ZStackAdapter({}, { path: "none" }, "", {});
adapter.queue = { execute: (f) => f() };
const Definition = load("adapter/z-stack/znp/definition.js").default;
const zdo = {};
for (const [name, node, cluster, ...args] of [
	["networkAddress", 0xfffd, 0x0000, device, false, 0], ["ieeeAddress", 0x1234, 0x0001, 0x1234, false, 0], ["nodeDescriptor", 0x1234, 0x0002, 0x1234], ["simpleDescriptor", 0x1234, 0x0004, 0x1234, 3], ["activeEndpoints", 0x1234, 0x0005, 0x1234],
	["bind", 0x1234, 0x0021, device, 3, 6, 3, "0x00124b0009d80ba7", 0, 1], ["bindGroup", 0x1234, 0x0021, device, 3, 6, 1, "0xffffffffffffffff", 0x0abc, 0], ["unbind", 0x1234, 0x0022, device, 3, 6, 3, "0x00124b0009d80ba7", 0, 1],
	["neighbors", 0x1234, 0x0031, 2], ["routes", 0x1234, 0x0032, 0], ["bindings", 0x1234, 0x0033, 0], ["leave", 0x1234, 0x0034, device, 0], ["permitJoin", 0x1234, 0x0036, 180, 1, []], ["permitJoinAll", 0xfffc, 0x0036, 180, 1, []],
	["channelChange", 0xffff, 0x0038, [25], 0xfe, undefined, undefined, undefined], ["scan", 0x1234, 0x0038, [11, 15], 3, 2, undefined, undefined],
]) {
	const payload = Zdo.Buffalo.buildRequest(false, cluster, ...args);
	adapter.znp = { requestZdo: async (c, p) => { zdo[name] = { node, cluster, data: hex(payload), frame: hex(new Frame(1, ZDO, Definition[ZDO].find((d) => d.zdoClusterId === c).ID, p).toBuffer()) }; } };
	await adapter.sendZdo(device, node, cluster, payload, true);
}

// ── What a stick sends ──────────────────────────────────────────────────────

const received = {};
const from = (name, h) => {
	const b = bytes(h);
	const f = Frame.fromBuffer(b[1], b.length - 1, b);
	received[name] = { frame: h, read: JSON.parse(JSON.stringify(ZpiObject.fromUnpiFrame(f).payload, (_, v) => (v?.type === "Buffer" ? hex(v.data) : v))) };
};
const event = (subsystem, command, h) => hex(new Frame(2, subsystem, command, bytes(h)).toBuffer());
from("message", event(AF, 0x81, "0000060034120301007f00785634120005180a0001ff"));
from("groupMessage", event(AF, 0x81, "bc0a060034120301017f0078563412000401020304"));
from("longMessage", event(AF, 0x82, "0000000102785600000000000014ffff01006500785634120005001801020304"));
from("joined", event(ZDO, 0xca, "341278563412004b12000000"));
from("left", event(ZDO, 0xc9, "341278563412004b1200000000"));
from("leftToComeBack", event(ZDO, 0xc9, "341278563412004b1200000001"));
from("concentrator", event(ZDO, 0xc8, "341278563412004b120001"));
from("announced", event(ZDO, 0xc1, "3412341278563412004b120080"));
from("networkAddress", event(ZDO, 0x80, "0078563412004b12003412000201000200"));
from("nodeDescriptor", event(ZDO, 0x82, "341200341202408e5f1150a000002ca00000"));
from("simpleDescriptor", event(ZDO, 0x84, "34120034121003040151000103000006000500011900"));
from("activeEndpoints", event(ZDO, 0x85, "3412003412020103"));
from("neighbors", event(ZDO, 0xb1, "341200030001779fd609004b120078563412004b1200341225020fff"));
from("bind", event(ZDO, 0xa1, "341200"));

fs.writeFileSync(output, `${JSON.stringify({ herdsman: JSON.parse(fs.readFileSync(path.join(herdsman, "package.json"))).version, backup: open, restores, commands, zdo, received }, null, "\t")}\n`);
