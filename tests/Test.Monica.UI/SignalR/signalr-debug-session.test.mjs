import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { registerHooks } from "node:module";
import test from "node:test";

const moduleUrl = new URL("../../../src/Messaging/Monica.SignalR.UI/wwwroot/UISignalR/signalr-debug.js", import.meta.url);
const rovingIndex = new URL("../../../src/UI/Monica.UI.Console/wwwroot/js/roving-index.js", import.meta.url);
const hook = registerHooks({
    resolve(specifier, context, nextResolve) {
        return nextResolve(specifier === "../../Monica.UI.Console/js/roving-index.js" ? rovingIndex.href : specifier, context);
    }
});
test.after(() => hook.deregister());

function deferred() {
    let resolve;
    let reject;
    const promise = new Promise((promiseResolve, promiseReject) => {
        resolve = promiseResolve;
        reject = promiseReject;
    });
    return { promise, resolve, reject };
}

class FakeConnection {
    constructor(startGate, startCalled = deferred(), stopError = null) {
        this.connectionId = "connection-1";
        this.state = "Disconnected";
        this.startGate = startGate;
        this.startCalled = startCalled;
        this.stopError = stopError;
        this.stopCalls = 0;
        this.handlers = new Map();
    }

    onclose(handler) {
        this.oncloseHandler = handler;
    }

    onreconnecting(handler) {
        this.onreconnectingHandler = handler;
    }

    onreconnected(handler) {
        this.onreconnectedHandler = handler;
    }

    on(methodName, handler) {
        this.handlers.set(methodName, handler);
    }

    off(methodName) {
        this.handlers.delete(methodName);
    }

    async start() {
        this.startCalled.resolve();
        await this.startGate.promise;
        this.state = "Connected";
    }

    async stop() {
        this.stopCalls++;
        this.state = "Disconnected";
        if (this.stopError) {
            throw this.stopError;
        }
    }

    async invoke() {
    }
}

function installSignalRFake(connection) {
    class FakeBuilder {
        withUrl() {
            return this;
        }

        configureLogging() {
            return this;
        }

        withAutomaticReconnect() {
            return this;
        }

        build() {
            return connection;
        }
    }

    globalThis.signalR = {
        HubConnectionBuilder: FakeBuilder,
        HubConnectionState: { Connected: "Connected" },
        LogLevel: { Information: "Information" }
    };
}

function createCallback() {
    const invocations = [];
    return {
        invocations,
        invokeMethodAsync(method, ...args) {
            invocations.push([method, ...args]);
            return Promise.resolve();
        }
    };
}

test("all JavaScript-to-.NET callbacks use the tracked callback path", async () => {
    const source = await readFile(moduleUrl, "utf8");

    assert.equal(source.match(/invokeMethodAsync/g)?.length, 1);
    assert.match(source, /pendingCallbacks\.add\(callbackPromise\)/);
    assert.match(source, /Promise\.allSettled\(\[\.\.\.pendingCallbacks\]\)/);
});

test("catalog inspection can create and retire a session without loading a hub client", async () => {
    const { createSession } = await import(`${moduleUrl.href}?catalog=${Date.now()}`);
    const original = globalThis.signalR;
    delete globalThis.signalR;
    try {
        const session = await createSession(createCallback());
        assert.equal((await session.invokeMethod("Ping", [])).success, false);
        await session.shutdown();
        assert.equal(globalThis.signalR, undefined);
    } finally {
        globalThis.signalR = original;
    }
});

test("shutdown overlapping connect suppresses publication and forces post-start cleanup", async () => {
    const startGate = deferred();
    const connection = new FakeConnection(startGate);
    installSignalRFake(connection);
    const callback = createCallback();
    const { createSession } = await import(`${moduleUrl.href}?overlap=${Date.now()}`);
    const session = await createSession(callback);

    const connectPromise = session.connect("/hub", "");
    await connection.startCalled.promise;
    const shutdownPromise = session.shutdown();
    await shutdownPromise;
    assert.equal(connection.stopCalls, 1);

    startGate.resolve();
    const connectResult = await connectPromise;

    assert.equal(connectResult.success, false);
    assert.equal(connection.stopCalls, 2);
    assert.equal(connection.state, "Disconnected");
    assert.equal(callback.invocations.length, 0);
});

test("repeated shutdown shares one drain while a late connection is disposed", async () => {
    const startGate = deferred();
    const connection = new FakeConnection(startGate);
    installSignalRFake(connection);
    const callback = createCallback();
    const { createSession } = await import(`${moduleUrl.href}?late=${Date.now()}`);
    const session = await createSession(callback);

    const connectPromise = session.connect("/hub", "");
    await connection.startCalled.promise;
    const firstShutdown = session.shutdown();
    const secondShutdown = session.shutdown();
    assert.strictEqual(firstShutdown, secondShutdown);

    await firstShutdown;
    assert.equal(connection.stopCalls, 1);
    startGate.resolve();
    await connectPromise;

    connection.onreconnectedHandler?.("late-connection");
    connection.oncloseHandler?.();
    assert.equal(connection.stopCalls, 2);
    assert.equal(connection.state, "Disconnected");
    assert.equal(callback.invocations.length, 0);
});

test("shutdown drains pending callbacks before releasing the callback reference", async () => {
    const startGate = deferred();
    startGate.resolve();
    const connection = new FakeConnection(startGate);
    installSignalRFake(connection);

    const callbackGate = deferred();
    let callbackCount = 0;
    const callback = {
        invokeMethodAsync() {
            callbackCount++;
            return callbackGate.promise;
        }
    };
    const { createSession } = await import(`${moduleUrl.href}?drain=${Date.now()}`);
    const session = await createSession(callback);

    const connectResult = await session.connect("/hub", "");
    assert.equal(connectResult.success, true);
    assert.ok(callbackCount > 0);

    const shutdownPromise = session.shutdown();
    let shutdownSettled = false;
    void shutdownPromise.then(() => { shutdownSettled = true; });
    await Promise.resolve();
    assert.equal(shutdownSettled, false);

    callbackGate.resolve();
    await shutdownPromise;
    assert.equal(shutdownSettled, true);
});

test("connection stop failure is reported only after callbacks drain", async () => {
    const startGate = deferred();
    startGate.resolve();
    const connection = new FakeConnection(startGate, deferred(), new Error("stop failed"));
    installSignalRFake(connection);

    const callbackGate = deferred();
    const callback = {
        invokeMethodAsync() {
            return callbackGate.promise;
        }
    };
    const { createSession } = await import(`${moduleUrl.href}?stopFailure=${Date.now()}`);
    const session = await createSession(callback);

    const connectResult = await session.connect("/hub", "");
    assert.equal(connectResult.success, true);

    const shutdownPromise = session.shutdown();
    let shutdownSettled = false;
    void shutdownPromise.then(() => { shutdownSettled = true; });
    await Promise.resolve();
    assert.equal(shutdownSettled, false);

    callbackGate.resolve();
    const shutdownResult = await shutdownPromise;

    assert.deepEqual(shutdownResult, { drained: true, error: "stop failed" });
    assert.equal(connection.stopCalls, 1);
    assert.equal(shutdownSettled, true);
});

test("listener receipts carry exact route and connection generation and disappear after disconnect", async () => {
    const startGate = deferred();
    startGate.resolve();
    const connection = new FakeConnection(startGate);
    installSignalRFake(connection);
    const callback = createCallback();
    const { createSession } = await import(`${moduleUrl.href}?listenerIdentity=${Date.now()}`);
    const session = await createSession(callback);

    const result = await session.connect("/first", "", 7);
    assert.deepEqual(result, { success: true, connectionId: "connection-1" });
    assert.equal(session.registerListener("Echo", "Old display", "/first").success, true);
    connection.handlers.get("Echo")?.(42);
    assert.ok(callback.invocations.some(entry => JSON.stringify(entry)
        === JSON.stringify(["OnMethodReceived", "Echo", "[42]", "/first", 7])));
    assert.ok(callback.invocations.some(entry => JSON.stringify(entry)
        === JSON.stringify(["OnConnectionStatusChangedForSession", "Connected", 7])));

    await session.disconnect(8);
    assert.equal(connection.handlers.size, 0);
    assert.ok(callback.invocations.some(entry => JSON.stringify(entry)
        === JSON.stringify(["OnConnectionStatusChangedForSession", "Disconnected", 8])));
    await session.shutdown();
});
