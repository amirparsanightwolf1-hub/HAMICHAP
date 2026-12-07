// Ensure that a complete roll or sheet customer proof fits the printable
// area of a single A4 landscape page (297 x 210 mm, 5 mm margins).
// Works for the Print button as well as the browser's Ctrl+P/print menu.
let registered = false;
let prepared = false;
let pdfModulePromise;

function pdfModule() {
    pdfModulePromise ??= import("./pdfPreview.js");
    return pdfModulePromise;
}

function prepareProof() {
    const page = document.querySelector(".proof-page");
    const sheet = page?.querySelector(".proof-sheet");
    if (!page || !sheet) return;

    const root = document.documentElement;
    root.classList.add("proof-print-layout");
    page.style.setProperty("--proof-print-scale", "1");

    // CSS and browser printing use the same 287 mm sheet width. The
    // initial, unscaled height includes every field and arbitrary notes.
    const unit = document.createElement("div");
    unit.style.cssText =
        "position:absolute;visibility:hidden;pointer-events:none;width:100mm;height:100mm;";
    document.body.appendChild(unit);
    const pxPerMm = unit.getBoundingClientRect().width / 100;
    unit.remove();

    const height = Math.max(sheet.scrollHeight, sheet.getBoundingClientRect().height);
    const width = Math.max(sheet.scrollWidth, sheet.getBoundingClientRect().width);

    // 2 mm safety allowance for different Chromium/Firefox rounding.
    const usableHeight = 198 * pxPerMm;
    const usableWidth = 285 * pxPerMm;
    const factor = Math.min(1,
        usableHeight / Math.max(height, 1),
        usableWidth / Math.max(width, 1));

    page.style.setProperty("--proof-print-scale",
        String(Number.isFinite(factor) && factor > 0 ? factor : 1));
    prepared = true;
}

function finishProof() {
    if (!prepared) return;
    const page = document.querySelector(".proof-page");
    // Return to fast screen previews after the browser closes the print dialog.
    pdfModule().then(module => module.restorePdfAfterPrint(page))
        .catch(error => console.warn("Could not restore PDF previews:", error));
    page?.style.removeProperty("--proof-print-scale");
    document.documentElement.classList.remove("proof-print-layout");
    prepared = false;
}

export function registerProofPrint() {
    if (registered) return;
    window.addEventListener("beforeprint", prepareProof);
    window.addEventListener("afterprint", finishProof);
    registered = true;
}

async function loadPdfLib() {
    if (window.PDFLib?.PDFDocument) return window.PDFLib;

    await new Promise((resolve, reject) => {
        const existing = document.querySelector("script[data-proof-pdf-lib]");
        if (existing) {
            existing.addEventListener("load", resolve, { once: true });
            existing.addEventListener("error", reject, { once: true });
            if (window.PDFLib?.PDFDocument) resolve();
            return;
        }

        const script = document.createElement("script");
        script.src = new URL("../lib/pdf-lib/pdf-lib.min.js", import.meta.url).toString();
        script.dataset.proofPdfLib = "true";
        script.onload = resolve;
        script.onerror = () => reject(new Error("Could not load the PDF composer."));
        document.head.appendChild(script);
    });

    if (!window.PDFLib?.PDFDocument)
        throw new Error("The PDF composer did not initialize.");
    return window.PDFLib;
}

function copyComputedStyles(source, clone) {
    if (source.nodeType !== Node.ELEMENT_NODE || clone.nodeType !== Node.ELEMENT_NODE)
        return;

    const computed = getComputedStyle(source);
    for (const property of computed)
        clone.style.setProperty(property, computed.getPropertyValue(property), computed.getPropertyPriority(property));

    const sourceChildren = [...source.children];
    const cloneChildren = [...clone.children];
    for (let index = 0; index < sourceChildren.length; index++)
        copyComputedStyles(sourceChildren[index], cloneChildren[index]);
}

function inlineStylesheets() {
    const rules = [];
    for (const sheet of document.styleSheets) {
        try {
            for (const rule of sheet.cssRules) {
                let css = rule.cssText;
                if (sheet.href) {
                    css = css.replace(/url\((['"]?)(?!data:|blob:|https?:|\/)([^)'"]+)\1\)/g,
                        (_match, _quote, url) => `url("${new URL(url, sheet.href).href}")`);
                }
                rules.push(css);
            }
        } catch {
            // Cross-origin stylesheets are already reflected in copied computed styles.
        }
    }
    return rules.join("\n");
}

async function renderElementToPng(element, pixelScale = 2) {
    await document.fonts?.ready;
    const rect = element.getBoundingClientRect();
    const width = Math.max(1, rect.width);
    const height = Math.max(1, rect.height);
    const clone = element.cloneNode(true);
    copyComputedStyles(element, clone);
    clone.style.margin = "0";
    clone.style.position = "relative";

    clone.querySelectorAll(".no-print").forEach(node => node.remove());
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${width * pixelScale}" height="${height * pixelScale}" viewBox="0 0 ${width} ${height}"><foreignObject width="${width}" height="${height}"><div xmlns="http://www.w3.org/1999/xhtml"><style>${inlineStylesheets()}</style>${clone.outerHTML}</div></foreignObject></svg>`;
    const image = new Image();
    image.decoding = "async";
    image.src = URL.createObjectURL(new Blob([svg], { type: "image/svg+xml;charset=utf-8" }));
    try {
        await image.decode();
        const canvas = document.createElement("canvas");
        canvas.width = Math.ceil(width * pixelScale);
        canvas.height = Math.ceil(height * pixelScale);
        const context = canvas.getContext("2d");
        if (!context) throw new Error("Could not create the proof image.");
        context.drawImage(image, 0, 0, canvas.width, canvas.height);
        return { dataUrl: canvas.toDataURL("image/png"), width, height };
    } finally {
        URL.revokeObjectURL(image.src);
    }
}

async function fetchArtwork(url) {
    const source = new URL(url, window.location.href);
    if (source.origin !== window.location.origin ||
        !source.pathname.startsWith("/uploads/")) {
        throw new Error("Proof artwork must come from this application's uploads.");
    }
    const response = await fetch(source.href, { credentials: "same-origin" });
    if (!response.ok) throw new Error(`Could not load original artwork (HTTP ${response.status}).`);
    return new Uint8Array(await response.arrayBuffer());
}

function imageDataFromDataUrl(dataUrl) {
    const encoded = dataUrl.slice(dataUrl.indexOf(",") + 1);
    const binary = atob(encoded);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
}

export async function printProof() {
    if (prepared) return;
    try {
        prepareProof();
        const previewModule = await pdfModule();
        await previewModule.preparePdfForPrint(document.querySelector(".proof-page"));

        const { PDFDocument, PDFName, PDFObjectCopier } = await loadPdfLib();
        const sheet = document.querySelector(".proof-sheet");
        if (!sheet) throw new Error("The proof sheet is not available.");

        const snapshot = await renderElementToPng(sheet);
        const pdf = await PDFDocument.create();
        const pageWidth = 297 / 25.4 * 72;
        const pageHeight = 210 / 25.4 * 72;
        const margin = 5 / 25.4 * 72;
        const printableWidth = pageWidth - margin * 2;
        const printableHeight = pageHeight - margin * 2;
        const scale = Math.min(printableWidth / snapshot.width, printableHeight / snapshot.height);
        const drawWidth = snapshot.width * scale;
        const drawHeight = snapshot.height * scale;
        const offsetX = (pageWidth - drawWidth) / 2;
        const offsetTop = (pageHeight - drawHeight) / 2;
        const proofPage = pdf.addPage([pageWidth, pageHeight]);
        const proofImage = await pdf.embedPng(imageDataFromDataUrl(snapshot.dataUrl));
        proofPage.drawImage(proofImage, {
            x: offsetX,
            y: pageHeight - offsetTop - drawHeight,
            width: drawWidth,
            height: drawHeight
        });

        const sheetRect = sheet.getBoundingClientRect();
        const overlays = [
            ...sheet.querySelectorAll("img.proof-pdf-image[data-source-pdf-url][data-source-pdf-page]"),
            ...sheet.querySelectorAll("img[data-original-art-url][data-original-art-type='jpeg']")
        ];

        const sourcePdfCache = new Map();
        const parsedSourcePdfCache = new Map();
        const imageCache = new Map();
        let outputIntentCopied = false;
        for (const image of overlays) {
            const rect = image.getBoundingClientRect();
            const x = offsetX + (rect.left - sheetRect.left) * scale;
            const y = pageHeight - offsetTop - (rect.bottom - sheetRect.top) * scale;
            const width = rect.width * scale;
            const height = rect.height * scale;
            if (width <= 0 || height <= 0) continue;

            if (image.dataset.sourcePdfUrl) {
                const url = image.dataset.sourcePdfUrl;
                let sourceBytes = sourcePdfCache.get(url);
                if (!sourceBytes) {
                    sourceBytes = await fetchArtwork(url);
                    sourcePdfCache.set(url, sourceBytes);
                }
                let sourceDocument = parsedSourcePdfCache.get(url);
                if (!sourceDocument) {
                    sourceDocument = await PDFDocument.load(sourceBytes);
                    parsedSourcePdfCache.set(url, sourceDocument);
                }

                // Preserve the artwork's print condition/profile so Acrobat can
                // color-manage DeviceCMYK using the source document's intent.
                if (!outputIntentCopied) {
                    const sourceOutputIntents = sourceDocument.catalog.get(PDFName.of("OutputIntents"));
                    if (sourceOutputIntents) {
                        const copier = PDFObjectCopier.for(sourceDocument.context, pdf.context);
                        pdf.catalog.set(PDFName.of("OutputIntents"), copier.copy(sourceOutputIntents));
                        outputIntentCopied = true;
                    }
                }

                const sourcePage = Number(image.dataset.sourcePdfPage);
                const [embeddedPage] = await pdf.embedPdf(sourceDocument, [sourcePage]);
                proofPage.drawPage(embeddedPage, { x, y, width, height });
            } else {
                const url = image.dataset.originalArtUrl;
                let embeddedImage = imageCache.get(url);
                if (!embeddedImage) {
                    embeddedImage = await pdf.embedJpg(await fetchArtwork(url));
                    imageCache.set(url, embeddedImage);
                }
                proofPage.drawImage(embeddedImage, { x, y, width, height });
            }
        }

        const bytes = await pdf.save();
        const blob = new Blob([bytes], { type: "application/pdf" });
        const link = document.createElement("a");
        link.href = URL.createObjectURL(blob);
        const requestNumber = document.querySelector(".proof-sheet")?.dataset.requestNumber || "sales-request";
        link.download = `proof-${requestNumber.replace(/[^a-zA-Z0-9_-]/g, "_")}-cmyk.pdf`;
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
    } catch (error) {
        finishProof();
        throw error;
    }
    finishProof();
}

export function unregisterProofPrint() {
    if (registered) {
        window.removeEventListener("beforeprint", prepareProof);
        window.removeEventListener("afterprint", finishProof);
        registered = false;
    }
    finishProof();
}
