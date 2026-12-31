import { createCompanionDock } from "./companion-dock.js";
import { createNavBarLayoutObserver, focusFirstNavigation } from "./navbar-layout.js";
import { createNavigationPopoverObserver } from "./navigation-popover.js";
import { mount as mountMenu } from "../../Monica.UI.Primitives/popover.js";

// Language and account menus need only local dismissal. Mount after their children have
// been inserted, without a second import or a .NET reference per action.
customElements.define("mo-shell-menu", class extends HTMLElement {
    connectedCallback() {
        queueMicrotask(() => {
            if (this.isConnected) mountMenu(this.id);
        });
    }
});

// Navigation is present for the life of the Shell. The document owns these modules and each
// rendered menu owns just its observer, without another import or module handle per category.
globalThis.MoShell = { createCompanionDock, createNavBarLayoutObserver, createNavigationPopoverObserver };

// Focus the authorized tree in its render batch. A later server call can steal focus back
// after the user has already tabbed to a different control.
customElements.define("mo-context-navigation-tree", class extends HTMLElement {
    connectedCallback() {
        queueMicrotask(() => {
            const active = document.activeElement;
            if (!this.isConnected || matchMedia("(max-width: 929px)").matches) return;
            if (active === document.body || active?.matches('[aria-controls="mo-context-navigation"]'))
                focusFirstNavigation(this);
        });
    }
});
