// Load only when a copy command is activated, independently of any host scripts.
export async function copyText(text) {
    if (!text) return false;
    if (navigator.clipboard?.writeText) {
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            return false;
        }
    }

    // The clipboard API is absent on HTTP. Borrow focus just for the synchronous copy.
    const field = document.createElement('textarea');
    field.value = text;
    field.style.cssText = 'position:fixed;inset-inline-start:-10000px;top:0';
    const previous = document.activeElement;
    try {
        (previous?.closest('dialog[open]') ?? document.body).append(field);
        field.focus({ preventScroll: true });
        field.select();
        return document.execCommand('copy');
    } catch {
        return false;
    } finally {
        const restore = document.activeElement === field;
        field.remove();
        if (restore && previous?.isConnected) previous.focus({ preventScroll: true });
    }
}
