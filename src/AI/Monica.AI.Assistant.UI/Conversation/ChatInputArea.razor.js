const SKILL_PREFIX = "[$skills:";
const MCP_PREFIX = "[$mcp:";
const TOKEN_END = "]";

export function initComposerKeyboard(root, dotNetRef, initialValue, placeholder, referenceIcons, initialSessionId, initialSessionGeneration = 0) {
    const editor = root?.querySelector("[data-composer-editor]");
    const upload = root?.querySelector("[data-attachment-input]");
    if (!editor || !upload) {
        return {
            synchronize: () => false,
            matchesAttachmentSelection: () => false,
            completeAttachmentSelection: () => false,
            dispose: () => {},
            shutdown: () => Promise.resolve()
        };
    }

    const popup = root.querySelector("[data-reference-picker]");
    const picker = createReferencePicker(editor, popup);
    let isComposing = false;
    let hasPendingLocalInput = false;
    let currentValue = initialValue ?? "";
    let sessionId = initialSessionId ?? null;
    let sessionGeneration = initialSessionGeneration;
    let restoredVersion = -1;
    let disposed = false;
    let compositionTimeout = null;
    let attachmentSelection = null;
    const pendingCallbacks = new Set();

    let shutdownPromise = null;
    const shutdown = () => {
        if (shutdownPromise) {
            return shutdownPromise;
        }

        disposed = true;
        removalObserver.disconnect();
        picker.close();
        popup.removeEventListener("click", chooseReference);
        editor.removeEventListener("input", handleInput);
        editor.removeEventListener("keyup", rememberCaret);
        editor.removeEventListener("pointerup", rememberCaret);
        editor.removeEventListener("click", handleTokenClick);
        editor.removeEventListener("keydown", handleKeyDown);
        editor.removeEventListener("compositionstart", handleCompositionStart);
        editor.removeEventListener("compositionend", handleCompositionEnd);
        editor.removeEventListener("paste", handlePaste);
        upload.removeEventListener("change", handleAttachmentSelection, true);
        if (compositionTimeout !== null) {
            clearTimeout(compositionTimeout);
            compositionTimeout = null;
        }

        dotNetRef = null;
        shutdownPromise = Promise.allSettled(Array.from(pendingCallbacks));
        return shutdownPromise;
    };

    const removalObserver = new MutationObserver(() => {
        if (!root?.isConnected) {
            void shutdown();
        }
    });

    const observerRoot = root?.ownerDocument?.body;
    if (observerRoot) {
        removalObserver.observe(observerRoot, { childList: true, subtree: true });
    }

    const matchesRenderedOrigin = (id, generation) => root.isConnected
        && editor.dataset.sessionId === (id ?? "")
        && editor.dataset.sessionGeneration === String(generation);
    // Blazor owns contenteditable. A delayed synchronization must not re-enable a busy
    // editor or discard the first input after the rendered editor becomes editable.
    const canEdit = () => !disposed
        && editor.getAttribute("contenteditable") === "true"
        && matchesRenderedOrigin(sessionId, sessionGeneration);

    editor.setAttribute("data-placeholder", placeholder ?? "");
    if (matchesRenderedOrigin(sessionId, sessionGeneration)) {
        renderEditor(editor, currentValue, currentValue.length, referenceIcons);
    }

    const notifyInput = () => {
        if (!canEdit() || !dotNetRef) {
            return;
        }

        currentValue = readEditorText(editor);
        hasPendingLocalInput = true;
        const caretIndex = getCaretIndex(editor);
        if (editor.querySelector("div, p, br")) {
            // Chromium editing can introduce line blocks. Normalize only after composition has finished.
            renderEditor(editor, currentValue, caretIndex, referenceIcons);
        }
        const callback = dotNetRef.invokeMethodAsync("HandleComposerInput", currentValue, caretIndex, sessionId, sessionGeneration);
        pendingCallbacks.add(callback);
        callback
            .catch(() => {
            })
            .finally(() => pendingCallbacks.delete(callback));
    };

    const handleInput = event => {
        if (!canEdit()) return;
        if (isComposing || event.isComposing) {
            currentValue = readEditorText(editor);
            return;
        }

        notifyInput();
    };

    const handleKeyDown = event => {
        if (event.target.matches('button[data-reference-action]')) { event.stopPropagation(); return; }
        if (!canEdit()) {
            event.preventDefault();
            event.stopPropagation();
            return;
        }
        if (event.defaultPrevented) {
            return;
        }

        if (isComposing || isCompositionKey(event)) {
            event.stopPropagation();
            return;
        }

        if (event.key === "Enter" && event.shiftKey) {
            event.preventDefault();
            insertPlainText("\n");
            notifyInput();
            return;
        }

        if (picker.handleKey(event)) return;

        if (event.key === "Enter" && !event.shiftKey) {
            event.preventDefault();
        }
    };

    const handleCompositionStart = () => {
        if (!canEdit()) return;
        isComposing = true;
    };

    const handleCompositionEnd = () => {
        if (!canEdit()) return;
        isComposing = false;
        compositionTimeout = setTimeout(() => {
            compositionTimeout = null;
            if (!disposed && !isComposing) {
                notifyInput();
            }
        }, 0);
    };

    const handleAttachmentSelection = event => {
        // Keep InputFile's browser file IDs valid until Blazor has consumed this selection.
        if (upload.disabled || attachmentSelection || !canEdit() || !upload.files.length) {
            event.stopImmediatePropagation();
            return;
        }
        attachmentSelection = { sessionId, sessionGeneration };
    };

    const handlePaste = event => {
        const clipboard = event.clipboardData;
        if (!clipboard) return;
        event.preventDefault();
        if (!canEdit()) return;

        if (clipboard.files.length) {
            if (!upload.disabled && !attachmentSelection) {
                upload.files = clipboard.files;
                upload.dispatchEvent(new Event("change", { bubbles: true }));
            }
            return;
        }

        insertPlainText(clipboard.getData("text/plain"));
    };

    // Commit the chip before the next keystroke, even over a high-latency circuit.
    const chooseReference = event => {
        const option = event.target.closest("[data-reference]");
        const search = option?.parentElement?.dataset.search;
        if (!search || !canEdit() || isComposing) return;
        const end = getCaretIndex(editor);
        const start = end - search.length;
        if (start < 0 || currentValue.slice(start, end) !== search) return;

        const suffix = currentValue.slice(end);
        const separator = suffix && !/^\s/.test(suffix) ? " " : "";
        const prefix = currentValue.slice(0, start) + option.dataset.reference + separator;
        picker.close();
        editor.focus({ preventScroll: true });
        renderEditor(editor, prefix + suffix, prefix.length, referenceIcons);
        notifyInput();
    };

    const handleTokenClick = event => {
        const button = event.target.closest("button[data-reference-action]");
        const badge = button?.closest("[data-token]");
        if (!badge || !editor.contains(badge) || !matchesRenderedOrigin(sessionId, sessionGeneration) || disposed) return;
        event.preventDefault();
        event.stopPropagation();
        if (button.dataset.referenceAction === "inspect" && dotNetRef) {
            const call = dotNetRef.invokeMethodAsync("HandleReferenceInspection", badge.dataset.token, sessionId, sessionGeneration);
            pendingCallbacks.add(call);
            call.catch(() => {}).finally(() => pendingCallbacks.delete(call));
        } else if (button.dataset.referenceAction === "remove" && canEdit()) {
            const caret = document.createRange();
            caret.setStartBefore(badge);
            caret.collapse(true);
            badge.remove();
            editor.focus({ preventScroll: true });
            const selection = window.getSelection();
            selection?.removeAllRanges();
            selection?.addRange(caret);
            notifyInput();
        }
    };

    // A cursor move alone does not emit an input event. Keep the draft selection across remounts.
    const rememberCaret = event => {
        if (event.type === "keyup" && !["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "End", "Home"].includes(event.key)) return;
        if (!canEdit() || isComposing || !dotNetRef || !editor.contains(document.getSelection()?.anchorNode)) return;
        const callback = dotNetRef.invokeMethodAsync("RememberCaret", getCaretIndex(editor), sessionId, sessionGeneration);
        pendingCallbacks.add(callback);
        callback.catch(() => {}).finally(() => pendingCallbacks.delete(callback));
    };
    popup.addEventListener("click", chooseReference);
    editor.addEventListener("keyup", rememberCaret);
    editor.addEventListener("pointerup", rememberCaret);
    editor.addEventListener("input", handleInput);
    editor.addEventListener("click", handleTokenClick);
    editor.addEventListener("keydown", handleKeyDown);
    editor.addEventListener("compositionstart", handleCompositionStart);
    editor.addEventListener("compositionend", handleCompositionEnd);
    editor.addEventListener("paste", handlePaste);
    upload.addEventListener("change", handleAttachmentSelection, true);

    return {
        matchesAttachmentSelection: (id, generation) => attachmentSelection !== null
            && attachmentSelection.sessionId === id && attachmentSelection.sessionGeneration === generation
            && canEdit(),
        completeAttachmentSelection: () => {
            attachmentSelection = null;
            upload.value = "";
            return true;
        },
        synchronize: (pickerOpen, nextDisabled, value, caretIndex, focus, force, nextSessionId, nextGeneration = 0, version = 0) => {
            const nextSession = nextSessionId ?? null;
            if (disposed || !matchesRenderedOrigin(nextSession, nextGeneration)) return false;

            // Restore the origin and its value together before allowing another native edit.
            const originChanged = nextSession !== sessionId || nextGeneration !== sessionGeneration;
            const restore = originChanged || (force === true && version !== restoredVersion);
            sessionId = nextSession;
            sessionGeneration = nextGeneration;
            if (originChanged) {
                isComposing = false;
                hasPendingLocalInput = false;
                if (compositionTimeout !== null) {
                    clearTimeout(compositionTimeout);
                    compositionTimeout = null;
                }
            }
            const nextValue = value ?? "";
            const preserveLocalInput = !restore && (isComposing || (hasPendingLocalInput && nextValue !== currentValue));
            if (!preserveLocalInput) {
                if (restore || nextValue !== currentValue || (nextValue.length > 0 && editor.childNodes.length === 0)) {
                    currentValue = nextValue;
                    renderEditor(editor, currentValue, normalizeCaret(caretIndex, currentValue), referenceIcons);
                } else if (focus === true) {
                    setCaretIndex(editor, normalizeCaret(caretIndex, currentValue));
                }
                hasPendingLocalInput = false;
                if (restore) restoredVersion = version;
            }
            picker.synchronize(pickerOpen && !nextDisabled && !preserveLocalInput && canEdit());
            if (focus === true && !nextDisabled && canEdit()) editor.focus();
            return true;
        },
        dispose: shutdown,
        shutdown
    };
}

function isCompositionKey(event) {
    return event.isComposing
        || event.key === "Process"
        || event.keyCode === 229;
}

// Candidate discovery belongs to the chat draft. Navigation and the active descendant stay local.
function createReferencePicker(editor, popup) {
    let tracking;
    let active;

    function position() {
        const anchor = editor.getBoundingClientRect();
        const roomAbove = anchor.top - 8;
        const roomBelow = innerHeight - anchor.bottom - 8;
        const above = roomAbove >= roomBelow;
        popup.style.maxHeight = Math.min(276, Math.max(0, above ? roomAbove : roomBelow)) + "px";
        popup.style.left = Math.max(4, Math.min(anchor.left, innerWidth - popup.offsetWidth - 4)) + "px";
        popup.style.top = (above ? anchor.top - popup.offsetHeight - 4 : anchor.bottom + 4) + "px";
    }

    function highlight(option) {
        if (active === option) return;
        active?.setAttribute("aria-selected", "false");
        active = option;
        if (active) {
            active.setAttribute("aria-selected", "true");
            editor.setAttribute("aria-activedescendant", active.id);
            active.scrollIntoView({ block: "nearest" });
        } else {
            editor.removeAttribute("aria-activedescendant");
        }
    }

    function close() {
        tracking?.abort();
        tracking = null;
        highlight(null);
        if (popup.matches(":popover-open")) popup.hidePopover();
    }

    function synchronize(open) {
        if (!open) return close();
        if (!tracking) {
            tracking = new AbortController();
            const signal = tracking.signal;
            window.addEventListener("resize", position, { signal });
            document.addEventListener("scroll", position, { capture: true, signal });
            // Keep the editor caret while a pointer chooses an option.
            popup.addEventListener("mousedown", e => e.preventDefault(), { signal });
            popup.showPopover();
        }
        position();
        if (!popup.contains(active)) highlight(popup.querySelector('[role="option"]'));
        if (active) editor.setAttribute("aria-activedescendant", active.id);
    }

    function handleKey(event) {
        if (!tracking) return false;
        if (event.key === "Escape") {
            close();
            // Prevent the native Escape action, but let Blazor close the draft picker.
            event.preventDefault();
            return true;
        }
        const rows = [...popup.querySelectorAll('[role="option"]')];
        if (event.key === "ArrowDown" || event.key === "ArrowUp") {
            const delta = event.key === "ArrowDown" ? 1 : -1;
            if (rows.length) highlight(rows[(rows.indexOf(active) + delta + rows.length) % rows.length]);
        } else if (event.key === "Enter" || event.key === "Tab") {
            if (!active && event.key === "Tab") return false;
            if (!event.repeat) active?.click();
        } else {
            return false;
        }
        event.preventDefault();
        event.stopPropagation();
        return true;
    }

    return { synchronize, handleKey, close };
}
function renderEditor(editor, value, caretIndex, referenceIcons) {
    editor.replaceChildren(...createEditorNodes(value, referenceIcons));
    setCaretIndex(editor, normalizeCaret(caretIndex, value));
}

function createEditorNodes(value, referenceIcons) {
    const nodes = [];
    for (const segment of parseReferenceSegments(value)) {
        if (segment.kind === null) {
            nodes.push(document.createTextNode(segment.text));
            continue;
        }

        nodes.push(createReferenceTokenNode(segment, referenceIcons));
    }

    // A terminal text newline needs a native empty-line box for Chromium's next insertion.
    if (value.endsWith("\n")) nodes.push(document.createElement("br"));
    return nodes;
}

function createReferenceTokenNode(segment, referenceIcons) {
    const badge = document.createElement("span");
    badge.className = `composer-reference-token ${segment.kind}`;
    badge.contentEditable = "false";
    badge.dataset.token = segment.token;

    const inspect = document.createElement("button");
    inspect.type = "button";
    inspect.className = "composer-reference-open";
    inspect.dataset.referenceAction = "inspect";
    inspect.setAttribute("aria-label", `${referenceIcons.inspectLabel}: ${segment.text}`);
    const icon = createReferenceIconNode(referenceIcons?.[segment.kind]);
    if (icon !== null) inspect.appendChild(icon);
    const label = document.createElement("span");
    label.className = "composer-reference-token-label";
    label.textContent = `${segment.kind}:${segment.text}`;
    inspect.appendChild(label);
    badge.appendChild(inspect);

    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "composer-reference-remove";
    remove.dataset.referenceAction = "remove";
    remove.setAttribute("aria-label", `${referenceIcons.removeLabel}: ${segment.text}`);
    remove.textContent = "×";
    badge.appendChild(remove);

    return badge;
}

function createReferenceIconNode(pathData) {
    if (!pathData) {
        return null;
    }

    const svgNamespace = "http://www.w3.org/2000/svg";
    const svg = document.createElementNS(svgNamespace, "svg");
    svg.setAttribute("class", "composer-reference-token-icon");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("aria-hidden", "true");
    svg.setAttribute("focusable", "false");
    svg.innerHTML = pathData;
    return svg;
}

function parseReferenceSegments(value) {
    if (!value) {
        return [];
    }

    const segments = [];
    let index = 0;

    while (index < value.length) {
        const tokenStart = value.indexOf("[$", index);
        if (tokenStart < 0) {
            addTextSegment(segments, value.slice(index));
            break;
        }

        if (tokenStart > index) {
            addTextSegment(segments, value.slice(index, tokenStart));
        }

        const tokenEnd = value.indexOf(TOKEN_END, tokenStart + 2);
        if (tokenEnd < 0) {
            addTextSegment(segments, value.slice(tokenStart));
            break;
        }

        const token = value.slice(tokenStart, tokenEnd + 1);
        const parsed = parseReferenceToken(token);
        if (parsed === null) {
            addTextSegment(segments, token);
        } else {
            segments.push(parsed);
        }

        index = tokenEnd + 1;
    }

    return segments;
}

function parseReferenceToken(token) {
    if (token.startsWith(SKILL_PREFIX)) {
        return createReferenceSegment("skills", SKILL_PREFIX, token);
    }

    if (token.startsWith(MCP_PREFIX)) {
        return createReferenceSegment("mcp", MCP_PREFIX, token);
    }

    return null;
}

function createReferenceSegment(kind, prefix, token) {
    const name = token.slice(prefix.length, -1).trim();
    if (name.length === 0) {
        return null;
    }

    return {
        kind,
        text: name,
        token
    };
}

function addTextSegment(segments, text) {
    if (text.length > 0) {
        segments.push({
            kind: null,
            text,
            token: null
        });
    }
}

function readEditorText(editor) {
    return readEditorPosition(editor).value;
}

function getCaretIndex(editor) {
    const selection = window.getSelection();
    if (!selection || selection.rangeCount === 0) {
        return readEditorText(editor).length;
    }

    const result = readEditorPosition(editor, selection.anchorNode, selection.anchorOffset);
    return result.caret ?? result.value.length;
}

function readEditorPosition(editor, targetNode = null, targetOffset = 0) {
    let value = "";
    let caret = null;
    const isLineBlock = node => node.nodeType === Node.ELEMENT_NODE
        && (node.tagName === "DIV" || node.tagName === "P");
    const visit = node => {
        if (node.nodeType === Node.TEXT_NODE) {
            if (node === targetNode) caret = value.length + Math.min(targetOffset, node.nodeValue?.length ?? 0);
            value += node.nodeValue ?? "";
        } else if (node.nodeType === Node.ELEMENT_NODE && node.dataset?.token) {
            if (node === targetNode || node.contains(targetNode)) caret = value.length;
            value += node.dataset.token;
        } else if (node.nodeType === Node.ELEMENT_NODE && node.tagName === "BR") {
            if (node === targetNode) caret = value.length;
            value += "\n";
        } else if (node.nodeType === Node.ELEMENT_NODE) {
            visitChildren(node);
        }
    };
    const visitChildren = container => {
        let previous = null;
        const children = container.childNodes;
        for (let index = 0; index < children.length; index++) {
            if (container === targetNode && targetOffset === index) caret = value.length;
            const child = children[index];
            // A final BR in an editable line is Chromium's empty-line caret placeholder.
            const filler = index === children.length - 1 && child.nodeName === "BR"
                && (container === editor || isLineBlock(container));
            if (filler) {
                if (child === targetNode) caret = value.length;
                continue;
            }
            if (child.nodeType !== Node.TEXT_NODE && child.nodeType !== Node.ELEMENT_NODE) continue;
            if (previous !== null && (isLineBlock(previous) || isLineBlock(child))) value += "\n";
            visit(child);
            previous = child;
        }
        if (container === targetNode && targetOffset >= children.length) caret = value.length;
    };
    visitChildren(editor);
    return { value, caret };
}

function setCaretIndex(editor, caretIndex) {
    const range = document.createRange();
    const position = findCaretPosition(editor, caretIndex);
    range.setStart(position.node, position.offset);
    range.collapse(true);

    const selection = window.getSelection();
    selection?.removeAllRanges();
    selection?.addRange(range);
}

function findCaretPosition(editor, caretIndex) {
    if (editor.lastChild?.nodeName === "BR" && caretIndex === readEditorText(editor).length) {
        return { node: editor, offset: editor.childNodes.length - 1 };
    }
    let remaining = caretIndex;

    for (const node of editor.childNodes) {
        const result = findCaretPositionInNode(node, remaining);
        if (result.found) {
            return result.position;
        }

        remaining -= result.length;
    }

    return {
        node: editor,
        offset: editor.childNodes.length
    };
}

function findCaretPositionInNode(node, remaining) {
    if (node.nodeType === Node.TEXT_NODE) {
        const length = node.nodeValue?.length ?? 0;
        if (remaining <= length) {
            return {
                found: true,
                position: {
                    node,
                    offset: remaining
                },
                length
            };
        }

        return { found: false, position: null, length };
    }

    if (node.nodeType !== Node.ELEMENT_NODE) {
        return { found: false, position: null, length: 0 };
    }

    if (node.dataset?.token) {
        const tokenLength = node.dataset.token.length;
        if (remaining <= tokenLength) {
            return {
                found: true,
                position: positionNearToken(node, remaining, tokenLength),
                length: tokenLength
            };
        }

        return { found: false, position: null, length: tokenLength };
    }

    let total = 0;
    for (const child of node.childNodes) {
        const result = findCaretPositionInNode(child, remaining - total);
        if (result.found) {
            return result;
        }

        total += result.length;
    }

    return { found: false, position: null, length: total };
}

function positionNearToken(tokenNode, remaining, tokenLength) {
    const parent = tokenNode.parentNode;
    const index = Array.prototype.indexOf.call(parent.childNodes, tokenNode);
    return {
        node: parent,
        offset: remaining < tokenLength ? index : index + 1
    };
}

function normalizeCaret(caretIndex, value) {
    if (!Number.isFinite(caretIndex)) {
        return value.length;
    }

    return Math.max(0, Math.min(caretIndex, value.length));
}

function insertPlainText(text) {
    document.execCommand("insertText", false, text);
}
