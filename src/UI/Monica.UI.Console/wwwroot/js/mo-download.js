/** Trigger a download for an existing Blob. The caller chooses the filename and supplies the bytes. */
export function downloadBlob(blob, fileName, host = document.body) {
    const anchor = document.createElement("a");
    anchor.download = fileName;
    anchor.rel = "noopener";
    anchor.hidden = true;
    const url = URL.createObjectURL(blob);
    try {
        anchor.href = url;
        host.appendChild(anchor);
        anchor.click();
        return true;
    } finally {
        // Give the browser time to consume the URL after the click.
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        anchor.remove();
    }
}
