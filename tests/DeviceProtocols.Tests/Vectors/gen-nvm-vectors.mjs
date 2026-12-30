// Writes nvm-vectors.json: made-up NVM contents, and the start of the SHA-256 of the images zwave-js builds from them and converts
// them to. NvmConverterTests compares the C# port with it.
//
//   node gen-nvm-vectors.mjs <zwave-js checkout> <folder with node_modules/esbuild and node_modules/semver> [output] [seed ...]
//
// zwave-js needs no install: esbuild bundles nvmedit from its sources, and packages it does not use here are stubbed. The
// patches below are the places where the C# port is meant to differ (see the remarks in the CL.DeviceProtocols.Protocols.ZWave.Nvm classes).
import { createHash } from "node:crypto";
import fs from "node:fs";
import { createRequire } from "node:module";
import os from "node:os";
import path from "node:path";
import { pathToFileURL } from "node:url";

const [, , zwaveJs, tools, output = "nvm-vectors.json", ...seeds] = process.argv;
const packages = path.resolve(zwaveJs, "packages").replaceAll("\\", "/");
const require = createRequire(path.resolve(tools, "package.json"));
const esbuild = require("esbuild");

const patches = [
	// The remembered header of a fragment had the size of the whole object.
	["NVM3.ts", "getObjectHeader(object, objOffset)", "getObjectHeader(fragment, objOffset)"],
	// A last fragment that fills its page was marked as "next".
	["object.ts", /: data\.length \+ NVM3_OBJ_HEADER_SIZE_LARGE\s+< maxFragmentSizeWithHeader/, ": offset + fragmentSize >= obj.data!.length"],
	// From format 3 on the controller information file needs its Long Range form.
	["convert.ts", "target.controller.lastNodeIdLR ??= 255;", "target.controller.sucAwarenessPushNeeded = undefined; target.controller.lastNodeIdLR ??= 255;"],
	// Empty Long Range slots were compared with a value of another length.
	["NodeInfoFiles.ts", /(offset \+ LR_NODEINFO_SIZE,\s+\);\s+if \()entry\.equals\(emptyNodeInfo\)/, "$1entry.every((b) => b === 0xff)"],
	// Power levels wrapped around in the one-byte form.
	["ApplicationRFConfigFile.ts", "this.payload.writeIntLE(this.txPower * 10, 1, 1);", "this.payload.writeIntLE(Math.max(-128, Math.min(127, this.txPower * 10)), 1, 1);"],
	["ApplicationRFConfigFile.ts", "this.payload.writeIntLE(this.measured0dBm * 10, 2, 1);", "this.payload.writeIntLE(Math.max(-128, Math.min(127, this.measured0dBm * 10)), 2, 1);"],
];

const stubs = `
const all = new WeakMap(), R = Reflect;
R.defineMetadata = (k, v, t) => { let m = all.get(t); if (!m) all.set(t, m = new Map()); m.set(k, v); };
R.getMetadata = (k, t) => { for (let o = t; o; o = Object.getPrototypeOf(o)) { const m = all.get(o); if (m?.has(k)) return m.get(k); } };
R.hasMetadata = (k, t) => R.getMetadata(k, t) !== undefined;
exports.isObject = (x) => typeof x === "object" && x !== null && !Array.isArray(x);
exports.isArray = Array.isArray;
exports.assertNever = (x) => { throw new Error("unexpected " + x); };
exports.clamp = (v, a, b) => Math.min(b, Math.max(a, v));`;

const dir = fs.mkdtempSync(path.join(os.tmpdir(), "nvm-vectors-"));
const bundle = path.join(dir, "nvmedit.mjs");
await esbuild.build({
	stdin: { contents: `export * from "${packages}/nvmedit/src/convert.ts";`, resolveDir: dir, loader: "ts" },
	bundle: true,
	platform: "node",
	format: "esm",
	outfile: bundle,
	logLevel: "error",
	tsconfigRaw: { compilerOptions: { experimentalDecorators: true, useDefineForClassFields: false, target: "es2022" } },
	plugins: [{
		name: "zwave-js-sources",
		setup(b) {
			const to = (filter, target) => b.onResolve({ filter }, () => ({ path: `${packages}/${target}` }));
			to(/^@zwave-js\/core$/, "core/src/index.ts");
			to(/^@zwave-js\/core\/error$/, "core/src/error/ZWaveError.ts");
			to(/^@zwave-js\/core\/reflection$/, "core/src/reflection/decorators.ts");
			to(/^@zwave-js\/shared$/, "shared/src/index.ts");
			to(/^#crypto_primitives$/, "core/src/crypto/primitives/primitives.node.ts");
			b.onResolve({ filter: /^semver/ }, (a) => ({ path: require.resolve(a.path) }));
			b.onResolve({ filter: /^pathe$/ }, () => ({ path: "node:path", external: true }));
			b.onResolve({ filter: /^(reflect-metadata|dayjs|fflate|nrf-intel-hex|alcalzone-shared.*)$/ }, () => ({ path: "stubs", namespace: "stubs" }));
			b.onLoad({ filter: /.*/, namespace: "stubs" }, () => ({ contents: stubs, loader: "js" }));
			b.onLoad({ filter: /nvmedit.src.*\.ts$/ }, (a) => {
				let contents = fs.readFileSync(a.path, "utf8");
				for (const [file, from, to] of patches) {
					if (path.basename(a.path) !== file) continue;
					const patched = contents.replace(from, to);
					if (patched === contents) throw new Error(`The patch for ${file} no longer applies`);
					contents = patched;
				}
				return { contents, loader: "ts" };
			});
		},
	}],
});
const nvmedit = await import(pathToFileURL(bundle).href);

// ── Made-up contents ────────────────────────────────────────────────────────

function random(seed) {
	let a = seed * 0x9e3779b9 >>> 0;
	const next = () => {
		a = (a + 0x6d2b79f5) >>> 0;
		let t = a;
		t = Math.imul(t ^ (t >>> 15), t | 1);
		t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
		return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
	};
	const int = (min, max) => min + Math.floor(next() * (max - min + 1));
	return {
		int,
		bool: (p = 0.5) => next() < p,
		pick: (list) => list[int(0, list.length - 1)],
		some: (min, max, item) => Array.from({ length: int(min, max) }, item),
		ids: (max, p) => Array.from({ length: max }, (_, i) => i + 1).filter(() => next() < p),
		hex: (length) => Array.from({ length }, () => int(0, 255).toString(16).padStart(2, "0")).join(""),
	};
}

function makeModels(seed) {
	const r = random(seed);
	const ccs = [0x20, 0x25, 0x26, 0x31, 0x55, 0x59, 0x5e, 0x6c, 0x70, 0x72, 0x7a, 0x85, 0x86, 0x8e, 0x98, 0x9f];
	const beam = () => r.pick([false, false, "250ms", "1000ms"]);
	const route = () => r.bool(0.2) ? null : {
		beaming: beam(),
		protocolRate: r.int(1, 3),
		...(r.bool(0.8) ? { repeaterNodeIDs: r.some(0, 4, () => r.int(1, 232)) } : {}),
	};
	const device = () => ({
		isListening: r.bool(),
		isFrequentListening: beam(),
		isRouting: r.bool(),
		supportedDataRates: r.pick([[9600], [40000, 100000], [40000, 9600, 100000]]),
		protocolVersion: r.int(1, 3),
		optionalFunctionality: r.bool(),
		nodeType: r.int(0, 1),
		supportsSecurity: r.bool(),
		supportsBeaming: r.bool(),
		genericDeviceClass: r.int(1, 254),
		specificDeviceClass: r.bool(0.2) ? null : r.int(0, 254),
	});
	const nodes = {};
	for (const id of [1, ...r.ids(232, r.pick([0.03, 0.2, 1])).filter((id) => id > 1)]) {
		nodes[id] = id > 1 && r.bool(0.1) ? { isVirtual: true } : {
			isVirtual: r.bool(0.05),
			...device(),
			neighbors: r.ids(232, 0.1),
			sucUpdateIndex: r.int(0, 255),
			appRouteLock: r.bool(0.1),
			routeSlaveSUC: r.bool(0.1),
			sucPendingUpdate: r.bool(0.1),
			pendingDiscovery: r.bool(0.1),
			lwr: route(),
			nlwr: route(),
		};
	}
	const lrNodes = {};
	for (const id of r.some(0, 6, () => r.int(256, r.pick([270, 1279])))) {
		lrNodes[id] = { ...device(), supportedDataRates: [100000], protocolVersion: 3, nodeType: 1, supportsSecurity: true };
	}
	const shared = {
		nodeId: r.int(1, 232),
		lastNodeId: r.int(1, 232),
		staticControllerNodeId: r.int(0, 232),
		sucLastIndex: r.int(0, 255),
		controllerConfiguration: r.pick([0x3c, 0x1c, 0x28, 0x02, 0x06, 0xff]),
		sucUpdateEntries: r.some(0, r.pick([3, 64]), () => ({
			nodeId: r.int(1, 232),
			changeType: r.int(1, 3),
			supportedCCs: r.some(0, 12, () => r.pick(ccs)),
			controlledCCs: r.some(0, 5, () => r.pick(ccs)),
		})),
		maxNodeId: r.pick([232, 255]),
		reservedId: r.pick([0, 255]),
		systemState: r.int(0, 3),
		preferredRepeaters: r.ids(232, 0.02),
	};
	const version = (kind) => r.pick(kind === 500 ? ["1.2", "5.39"] : ["7.0.0", "7.12.2", "7.19.3"]);
	const longRange = r.bool();
	const sharedFileSystem = r.bool();
	const model700 = {
		format: 0,
		meta: {
			sharedFileSystem,
			pageSize: r.pick(sharedFileSystem ? [1024, 2048, 8192] : [1024, 2048]),
			deviceFamily: r.int(0, 2047),
			writeSize: r.int(0, 1),
			memoryMapped: r.bool(),
		},
		controller: {
			protocolVersion: "7.0.0",
			applicationVersion: version(700),
			homeId: `0x${r.hex(4)}`,
			...shared,
			sucAwarenessPushNeeded: longRange ? null : r.int(0, 1),
			...(longRange
				? { lastNodeIdLR: r.int(255, 1279), maxNodeIdLR: r.int(0, 1279), reservedIdLR: 0, primaryLongRangeChannelId: r.int(0, 2), dcdcConfig: 255 }
				: {}),
			isListening: r.bool(0.8),
			optionalFunctionality: r.bool(),
			genericDeviceClass: r.pick([1, 2, 2]),
			specificDeviceClass: r.pick([1, 7]),
			commandClasses: {
				includedInsecurely: r.some(0, 35, () => r.pick(ccs)),
				includedSecurelyInsecureCCs: r.some(0, 8, () => r.pick(ccs)),
				includedSecurelySecureCCs: r.some(0, 8, () => r.pick(ccs)),
			},
			rfConfig: r.bool(0.2) ? null : {
				rfRegion: r.pick([0, 1, 9, 11, 32, 255]),
				txPower: r.int(-60, 200) / 10,
				measured0dBm: r.int(-60, 60) / 10,
				enablePTI: r.bool() ? null : 1,
				maxTXPower: r.bool() ? null : r.int(0, 200) / 10,
				nodeIdType: r.bool() ? null : r.int(1, 2),
			},
			applicationData: r.bool(0.2) ? null : r.hex(r.pick([1, 120, 121, 512, 1500])),
			applicationName: r.bool() ? null : r.pick(["Test", "Größe über dreißig Zeichen, also abgeschnitten"]),
		},
		nodes,
		lrNodes,
	};
	const model500 = {
		format: 500,
		meta: {
			library: r.pick(["static", "bridge"]),
			manufacturerID: r.int(0, 65535),
			firmwareID: r.int(0, 65535),
			productType: r.int(0, 65535),
			productID: r.int(0, 65535),
		},
		controller: {
			protocolVersion: "6.07",
			applicationVersion: version(500),
			ownHomeId: `0x${r.hex(4)}`,
			learnedHomeId: r.bool() ? null : `0x${r.hex(4)}`,
			...shared,
			// zwave-js crashes when the controller's own node is missing.
			nodeId: r.pick([0, +r.pick(Object.keys(nodes).filter((id) => "neighbors" in nodes[id]))]),
			watchdogStarted: r.int(0, 1),
			rfConfig: {
				powerLevelNormal: r.some(3, 3, () => r.int(0, 255)),
				powerLevelLow: r.some(3, 3, () => r.int(0, 255)),
				powerMode: r.int(0, 255),
				powerModeExtintEnable: r.int(0, 255),
				powerModeWutTimeout: r.int(0, 0xffffffff),
			},
			commandClasses: r.some(0, 35, () => r.pick(ccs)),
			applicationData: r.bool(0.2) ? null : "00".repeat(r.int(0, 3)) + "ff".repeat(r.int(0, 2)) + r.hex(r.pick([1, 512, 700])) + "00".repeat(4),
		},
		nodes,
	};
	return { model700, model500 };
}

// ── Images ──────────────────────────────────────────────────────────────────

console.error = () => {}; // zwave-js reports every file it moves to another page
const sha = (data) => createHash("sha256").update(data).digest("hex").slice(0, 24);

const vectors = [];
for (const seed of seeds.length ? seeds.map(Number) : [20, 34, 41, 55]) {
	const { model700, model500 } = makeModels(seed);
	const images = [];
	const build700 = {}, build500 = {};
	for (const sdk of ["7.0.0", "7.11.0", "7.12.2", "7.15.3", "7.17.2", "7.18.1", "7.19.3", "7.21.0", "8.1.2"]) {
		const image = await nvmedit.jsonToNVM(model700, sdk);
		build700[sdk] = sha(image);
		images.push({ name: sdk, image });
	}
	for (const protocol of ["4.62", "5.03", "6.07"]) {
		const image = await nvmedit.jsonToNVM500(model500, protocol);
		build500[protocol] = sha(image);
		images.push({ name: protocol, image });
	}
	const migrate = {};
	for (const source of images) {
		for (const target of images) {
			migrate[`${source.name} > ${target.name}`] = sha(await nvmedit.migrateNVM(source.image, target.image));
		}
	}
	vectors.push({ seed, model700, model500, build700, build500, migrate });
}
fs.writeFileSync(output, `[\n${vectors.map((v) => JSON.stringify(v)).join(",\n")}\n]\n`);
fs.rmSync(dir, { recursive: true });
