import "./permission-atlas.js";
import * as theme from "./theme-helper.js";
import * as culture from "./culture-helper.js";
import * as storage from "./mo-browser-storage.js";

// The Console loads these modules before activation. Resolve the existing namespace synchronously:
// even a cached import() can finish after Firefox has closed the outgoing document's socket.
const modules = { theme, culture, storage };
globalThis.MoConsole = { module: name => modules[name] };
