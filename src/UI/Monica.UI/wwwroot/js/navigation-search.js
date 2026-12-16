function observeKeys(target, handler, dotNetRef) {
    let disposed = false;
    const pending = new Set();
    const notify = (method, ...args) => {
        const callback = dotNetRef.invokeMethodAsync(method, ...args).catch(() => {
            // Disconnect may reject a callback that was already queued.
        }).finally(() => pending.delete(callback));
        pending.add(callback);
    };
    const onKeyDown = event => {
        if (!disposed) {
            handler(event, notify);
        }
    };
    target.addEventListener("keydown", onKeyDown);
    return {
        async dispose() {
            disposed = true;
            target.removeEventListener("keydown", onKeyDown);
            await Promise.allSettled(Array.from(pending));
        }
    };
}

// Listeners and the observer are scoped to the dialog nodes. Only activation calls Blazor.
export function bindPalette(root) {
    if (!root?.isConnected) return;
    const input = root.querySelector('input[role="combobox"]');
    const list = root.querySelector('[role="listbox"]');
    let rows = [];
    let current = -1;

    function select(index, scroll) {
        if (rows[current]) rows[current].setAttribute("aria-selected", "false");
        current = index;
        const row = rows[current];
        if (!row) {
            input.removeAttribute("aria-activedescendant");
            return;
        }
        row.setAttribute("aria-selected", "true");
        input.setAttribute("aria-activedescendant", row.id);
        if (scroll) {
            if (index === 0) list.scrollTop = 0;
            else row.scrollIntoView({ block: "nearest" });
        }
    }

    function sync() {
        if (rows[current]) rows[current].setAttribute("aria-selected", "false");
        rows = Array.from(list.querySelectorAll('button[role="option"]'));
        current = -1;
        select(rows.length ? 0 : -1, true);
    }

    const acknowledged = () => input.value === input.dataset.moQuery;
    const observer = new MutationObserver(sync);
    observer.observe(root, { attributes: true, attributeFilter: ["data-mo-revision"] });
    sync();
    input.addEventListener("keydown", event => {
        if (event.isComposing || event.keyCode === 229 || event.ctrlKey || event.metaKey || event.altKey ||
            !["ArrowDown", "ArrowUp", "Enter"].includes(event.key)) return;
        event.preventDefault();
        if (!rows.length || !acknowledged()) return;
        if (event.key === "Enter") {
            if (!event.repeat) rows[current]?.click();
            return;
        }
        select((current + (event.key === "ArrowDown" ? 1 : -1) + rows.length) % rows.length, true);
    });
    list.addEventListener("pointermove", event => {
        if (event.pointerType === "touch" || !acknowledged()) return;
        const row = event.target.closest('button[role="option"]');
        if (row && row !== rows[current]) select(rows.indexOf(row), false);
    });
    list.addEventListener("click", event => {
        if (event.target.closest('button[role="option"]') && !acknowledged()) {
            event.preventDefault();
            event.stopPropagation();
        }
    }, true);
}

export function observeFocusShortcut(dotNetRef) {
    return observeKeys(window, (event, notify) => {
        if (event.isComposing || event.keyCode === 229 || event.repeat || !event.altKey ||
            !event.shiftKey || event.ctrlKey || event.metaKey || event.key.toLowerCase() !== "f" ||
            document.querySelector("dialog[open]")) {
            return;
        }
        event.preventDefault();
        notify("ToggleFocusAsync");
    }, dotNetRef);
}
