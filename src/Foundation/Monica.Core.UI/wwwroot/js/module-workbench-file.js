import { downloadBlob } from "../../Monica.UI.Console/js/mo-download.js";

export function downloadJson(fileName, json) {
    const blob = new Blob([json], { type: "application/json;charset=utf-8" });
    downloadBlob(blob, fileName);
}
export function selectFile(input) {
    input.value = "";
    input.click();
}
