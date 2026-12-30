// Keep edits local until Apply. Native dialog cancellation (including Escape)
// leaves the job draft untouched and restores focus to the opener.
export function openPackaging(dialog, instructions) {
    dialog.querySelector("textarea").value = instructions;
    dialog.showModal();
}

export function applyPackaging(dialog) {
    const text = dialog.querySelector("textarea").value;
    dialog.close();
    return text;
}
