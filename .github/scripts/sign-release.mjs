import { createHash, createPrivateKey, createPublicKey, sign } from "node:crypto";
import { createReadStream, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import path from "node:path";
import { once } from "node:events";

const [executablePath, assetDirectory, version] = process.argv.slice(2);
const versionPattern = /^\d+\.\d+\.\d+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$/;
if (!executablePath || !assetDirectory || !versionPattern.test(version || "")) {
  throw new Error("Usage: node sign-release.mjs <executable> <asset-directory> <version>");
}
if (path.basename(executablePath) !== "ZHIMulToolkit.exe") {
  throw new Error("The release executable must be named ZHIMulToolkit.exe.");
}

const privatePem = process.env.UPDATE_SIGNING_PRIVATE_KEY?.replace(/\\n/g, "\n");
if (!privatePem?.trim()) {
  throw new Error("UPDATE_SIGNING_PRIVATE_KEY is required to sign update metadata.");
}

const publicKeySource = readFileSync("src/ZHIMulToolkit.Core/Updates/UpdateSigningPublicKey.cs", "utf8");
const publicKeyMatch = /internal const string Pem = """\r?\n([\s\S]*?)\r?\n\s*""";/.exec(publicKeySource);
if (!publicKeyMatch) {
  throw new Error("The pinned update public key could not be read.");
}

const publicPem = publicKeyMatch[1].split(/\r?\n/).map(line => line.replace(/^ {8}/, "")).join("\n") + "\n";
const privateKey = createPrivateKey(privatePem);
const pinnedPublicKey = createPublicKey(publicPem);
const derivedPublicKey = createPublicKey(privateKey);
const pinnedDer = pinnedPublicKey.export({ type: "spki", format: "der" });
const derivedDer = derivedPublicKey.export({ type: "spki", format: "der" });
if (!pinnedDer.equals(derivedDer)) {
  throw new Error("The configured update signing key does not match the application's pinned public key.");
}

mkdirSync(assetDirectory, { recursive: true });
const hash = createHash("sha256");
const executableStream = createReadStream(executablePath);
executableStream.on("data", chunk => hash.update(chunk));
await once(executableStream, "end");

const manifest = {
  Version: version,
  TagName: "v" + version,
  AssetName: path.basename(executablePath),
  Sha256: hash.digest("hex")
};
const manifestBytes = Buffer.from(JSON.stringify(manifest, null, 2) + "\n", "utf8");
const signature = sign("RSA-SHA256", manifestBytes, privateKey).toString("base64");

writeFileSync(path.join(assetDirectory, "update-manifest.json"), manifestBytes, { flag: "wx" });
writeFileSync(path.join(assetDirectory, "update-manifest.sig"), signature + "\n", { flag: "wx" });
console.log("Created signed update metadata for " + manifest.AssetName + ".");
