import assert from "node:assert/strict";
import { registerRevitTools, commandTimeoutMs } from "../build/tools/revit-tools.js";

const tool = registerRevitTools().find(t => t.name === "relink_material_images");
assert.ok(tool);
assert.deepEqual(tool.inputSchema.required, ["folderPath"]);
assert.equal(tool.inputSchema.properties.folderPath.type, "string");
assert.equal(tool.inputSchema.properties.dryRun.type, "boolean");
assert.equal(tool.inputSchema.properties.dryRun.default, false);
assert.equal(tool.annotations.readOnlyHint, false);
assert.equal(tool.annotations.destructiveHint, false);
assert.equal(commandTimeoutMs(tool.name), 300000);
console.log("Material image relinking MCP contract passed.");
