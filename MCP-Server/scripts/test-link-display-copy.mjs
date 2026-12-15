import assert from "node:assert/strict";
import { mock } from "node:test";
import { executeRevitTool, registerRevitTools } from "../build/tools/revit-tools.js";

const name = "copy_link_display_settings";
for (const profile of ["full", "architect", "mep", "structural", "fire-safety"]) {
    process.env.MCP_PROFILE = profile;
    const tool = registerRevitTools().find(t => t.name === name);
    assert.ok(tool, profile);
    assert.equal(tool.annotations.readOnlyHint, false);
    assert.equal(tool.annotations.destructiveHint, false);
}
delete process.env.MCP_PROFILE;

function client(status = "awaiting_input") {
    const calls = [];
    return {
        calls,
        status,
        connected: true,
        readFailures: 0,
        loseExecutionResponse: false,
        isConnected() { return this.connected; },
        async sendCommand(command, parameters) {
            calls.push({ command, parameters });
            if (command === "execute_link_display_copy") {
                assert.equal(this.status, "ready");
                this.status = "queued";
                if (this.loseExecutionResponse) throw new Error("Execution response lost");
            } else {
                assert.equal(command, name);
                if (parameters.action === "status" && this.readFailures-- > 0) throw new Error("Read failed");
                if (parameters.action === "cancel") this.status = "cancelled";
            }
            return { success: true, data: { requestId: "job", status: this.status } };
        }
    };
}

mock.timers.enable({ apis: ["setTimeout"] });
async function advance() {
    mock.timers.tick(1000);
    await new Promise(resolve => setImmediate(resolve));
}
function executions(fake) { return fake.calls.filter(call => call.command === "execute_link_display_copy").length; }

let fake = client();
assert.equal((await executeRevitTool(name, {}, fake)).status, "awaiting_input");
assert.equal(fake.calls[0].parameters.action, "open");
// The open request has already returned. No further AI tool call occurs in this scenario.
for (let index = 0; index < 35; index++) await advance();
assert.equal(executions(fake), 0);
fake.status = "ready"; // User confirms in the WPF form.
await advance();
assert.equal(executions(fake), 1);
assert.equal(fake.status, "queued");
fake.status = "running";
await advance();
fake.status = "completed";
await advance();
const terminalCalls = fake.calls.length;
await advance();
assert.equal(fake.calls.length, terminalCalls);

// Reopening the same window keeps exactly one background worker.
fake = client();
await executeRevitTool(name, { action: "open" }, fake);
await executeRevitTool(name, { action: "open" }, fake);
await advance();
assert.equal(fake.calls.filter(call => call.parameters.action === "status").length, 1);
fake.status = "ready";
await advance();
assert.equal(executions(fake), 1);
fake.connected = false;
const disconnectedCalls = fake.calls.length;
await advance();
assert.equal(fake.calls.length, disconnectedCalls);

// A lost queue response is recovered by querying state, without queueing a second copy.
fake = client();
fake.loseExecutionResponse = true;
await executeRevitTool(name, {}, fake);
fake.status = "ready";
await advance();
assert.equal(executions(fake), 1);
await advance();
assert.equal(executions(fake), 1);
fake.status = "completed";
await advance();

// Repeated failures cancel an unstarted job with a visible reason.
fake = client();
await executeRevitTool(name, {}, fake);
fake.readFailures = 3;
for (let index = 0; index < 3; index++) await advance();
assert.equal(fake.status, "cancelled");
assert.ok(fake.calls.at(-1).parameters.reason);
assert.equal(executions(fake), 0);

for (const status of ["completed", "failed", "cancelled"]) {
    fake = client(status);
    assert.equal((await executeRevitTool(name, { action: "status", requestId: "job" }, fake)).status, status);
    assert.equal(fake.calls.length, 1);
}
// Explicit result lookup stays a single read, including a confirmed legacy job.
fake = client("ready");
assert.equal((await executeRevitTool(name, { action: "status", requestId: "job" }, fake)).status, "ready");
await advance();
assert.equal(fake.calls.length, 1);

fake = client();
await executeRevitTool(name, {}, fake);
assert.equal((await executeRevitTool(name, { action: "cancel", requestId: "job" }, fake)).status, "cancelled");
await advance();
assert.equal(executions(fake), 0);
await assert.rejects(executeRevitTool(name, { action: "invalid" }, client()), /action/);
await assert.rejects(executeRevitTool(name, { action: "status" }, client()), /requestId/);
await assert.rejects(executeRevitTool(name, { action: "cancel", requestId: " " }, client()), /requestId/);
await assert.rejects(executeRevitTool(name, {}, {
    async sendCommand() { return { success: false, error: "Unsupported version" }; }
}), /Unsupported version/);
mock.timers.reset();
console.log("Link display copy profiles, automatic execution, duplicate prevention, recovery and cancellation checks passed.");
