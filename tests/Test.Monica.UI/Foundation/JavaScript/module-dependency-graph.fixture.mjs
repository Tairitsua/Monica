import { registerHooks } from "node:module";

const d3 = new URL("../../../../src/UI/Monica.UI.Console/wwwroot/lib/d3.min.mjs", import.meta.url);
const hook = registerHooks({
    resolve(specifier, context, nextResolve) {
        return nextResolve(specifier === "../../Monica.UI.Console/lib/d3.min.mjs" ? d3.href : specifier, context);
    }
});

export default await import("../../../../src/Foundation/Monica.Core.UI/wwwroot/js/module-dependency-graph.js")
    .finally(() => hook.deregister());
