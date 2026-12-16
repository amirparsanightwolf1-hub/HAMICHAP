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

let pdfLibPromise;
function loadPdfLib() {
    if (window.PDFLib?.PDFDocument) return Promise.resolve(window.PDFLib);
    pdfLibPromise ??= new Promise((resolve, reject) => {
        const script = document.createElement("script");
        const fail = () => {
            script.remove();
            pdfLibPromise = undefined;
            reject(new Error("Could not load the PDF composer."));
        };
        script.src = new URL("../lib/pdf-lib/pdf-lib.min.js", import.meta.url).href;
        script.onload = () => window.PDFLib?.PDFDocument ? resolve(window.PDFLib) : fail();
        script.onerror = fail;
        document.head.appendChild(script);
    });
    return pdfLibPromise;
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

async function fetchLocalAsset(url, artwork = false) {
    const source = new URL(url, document.baseURI);
    if (source.origin !== window.location.origin || (artwork && !source.pathname.startsWith("/uploads/")))
        throw new Error("Proof assets must come from this application.");

    const response = await fetch(source.href, { credentials: "same-origin" });
    if (!response.ok) throw new Error(`Could not load a proof asset (HTTP ${response.status}).`);
    return response;
}

function assetDataUrl(url, cache) {
    if (url.startsWith("data:")) return Promise.resolve(url);
    if (!cache.has(url)) {
        const data = (async () => {
            const blob = await (await fetchLocalAsset(url)).blob();
            return new Promise((resolve, reject) => {
                const reader = new FileReader();
                reader.onload = () => resolve(reader.result);
                reader.onerror = () => reject(reader.error);
                reader.readAsDataURL(blob);
            });
        })();
        cache.set(url, data);
    }
    return cache.get(url);
}

async function inlineFonts(cache) {
    const rules = [];
    const visited = new Set();
    function collect(sheet) {
        if (visited.has(sheet)) return;
        visited.add(sheet);
        try {
            for (const rule of sheet.cssRules) {
                if (rule.type === CSSRule.IMPORT_RULE && rule.styleSheet) collect(rule.styleSheet);
                if (rule.type === CSSRule.FONT_FACE_RULE) rules.push({ css: rule.cssText, href: sheet.href });
            }
        } catch { /* Cross-origin stylesheets are already reflected in computed styles. */ }
    }
    [...document.styleSheets].forEach(collect);

    const embedded = await Promise.all(rules.map(async ({ css, href }) => {
        try {
            const urls = [...css.matchAll(/url\(\s*["']?([^)"']+)["']?\s*\)/g)];
            for (const match of urls) {
                const data = await assetDataUrl(new URL(match[1], href || document.baseURI).href, cache);
                css = css.replace(match[0], `url("${data}")`);
            }
            return css;
        } catch {
            // A missing font should let the browser use the computed fallback fonts.
            return "";
        }
    }));
    return embedded.join("\n");
}

async function snapshotProof(sheet, overlayElements) {
    const rect = sheet.getBoundingClientRect();
    const clone = sheet.cloneNode(true);
    copyComputedStyles(sheet, clone);
    clone.style.margin = "0";
    clone.style.position = "relative";

    const assets = new Map();
    const originals = [...sheet.querySelectorAll("img")];
    const copies = [...clone.querySelectorAll("img")];
    await Promise.all(copies.map(async (copy, index) => {
        const original = originals[index];
        copy.removeAttribute("srcset");
        copy.removeAttribute("sizes");
        if (overlayElements.has(original)) {
            // Preserve layout space. The exporter places the source artwork over it.
            copy.removeAttribute("src");
            copy.style.visibility = "hidden";
            return;
        }
        const source = original.currentSrc || original.src;
        if (source) copy.src = await assetDataUrl(source, assets);
    }));
    clone.querySelectorAll(".no-print").forEach(node => node.remove());

    const svgNs = "http://www.w3.org/2000/svg";
    const htmlNs = "http://www.w3.org/1999/xhtml";
    const svg = document.createElementNS(svgNs, "svg");
    const width = Math.ceil(rect.width * 2);
    const height = Math.ceil(rect.height * 2);
    svg.setAttribute("width", width);
    svg.setAttribute("height", height);
    svg.setAttribute("viewBox", `0 0 ${rect.width} ${rect.height}`);
    const foreignObject = document.createElementNS(svgNs, "foreignObject");
    foreignObject.setAttribute("width", rect.width);
    foreignObject.setAttribute("height", rect.height);
    const content = document.createElementNS(htmlNs, "div");
    const style = document.createElementNS(htmlNs, "style");
    style.textContent = await inlineFonts(assets);
    content.append(style, clone);
    foreignObject.append(content);
    svg.append(foreignObject);

    // SVG images require XML syntax. Serializing the DOM also escapes proof text
    // and closes HTML elements such as images and line breaks correctly.
    const xml = new XMLSerializer().serializeToString(svg);
    // Chromium marks a blob SVG containing a foreignObject as origin-unclean.
    // A data URL with inlined assets can be read back from the canvas.
    const image = new Image();
    image.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(xml)}`;
    await image.decode();
    const canvas = document.createElement("canvas");
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext("2d");
    if (!context) throw new Error("Could not create the proof image.");
    context.drawImage(image, 0, 0);
    const png = await new Promise(resolve => canvas.toBlob(resolve, "image/png"));
    if (!png) throw new Error("Could not encode the proof image.");
    return await png.arrayBuffer();
}

function describePage(source, index) {
    const box = source.getCropBox();
    const rotation = (source.getRotation().angle % 360 + 360) % 360;
    const sideways = rotation === 90 || rotation === 270;
    return {
        source, box, rotation, pageNumber: index + 1,
        width: sideways ? box.height : box.width,
        height: sideways ? box.width : box.height
    };
}

async function prepareOriginalPages(sheet, PDFDocument, layoutPdfPages, restore) {
    const cache = new Map();
    const overlays = new Map();
    for (const container of sheet.querySelectorAll(".proof-pdf-pages[data-source-pdf-url]")) {
        const url = container.dataset.sourcePdfUrl;
        if (!cache.has(url)) {
            const original = await fetchLocalAsset(url, true);
            cache.set(url, await PDFDocument.load(await original.arrayBuffer()));
        }
        const document = cache.get(url);
        const pages = document.getPages().map(describePage);
        const previousChildren = [...container.childNodes];
        const previousStyle = container.getAttribute("style");
        container.setAttribute("data-exporting-pdf", "");
        restore.push(() => {
            container.removeAttribute("data-exporting-pdf");
            if (previousStyle === null) container.removeAttribute("style");
            else container.setAttribute("style", previousStyle);
            container.replaceChildren(...previousChildren);
            container.__proofPdfState?.refresh?.();
        });
        const positions = layoutPdfPages(container, pages);
        if (!positions.length) throw new Error("The original PDF pages do not fit in the proof.");
        positions.forEach((element, index) => overlays.set(element, { document, page: pages[index] }));
    }

    for (const image of sheet.querySelectorAll("img[data-original-art-url][data-original-art-type='jpeg']")) {
        await image.decode();
        overlays.set(image, { jpeg: image.dataset.originalArtUrl });
    }
    return overlays;
}

function artworkRect(element, jpeg) {
    const { left, top, width, height } = element.getBoundingClientRect();
    if (!jpeg || getComputedStyle(element).objectFit !== "contain") return { left, top, width, height };

    const scale = Math.min(width / element.naturalWidth, height / element.naturalHeight);
    const artworkWidth = element.naturalWidth * scale;
    const artworkHeight = element.naturalHeight * scale;
    return {
        left: left + (width - artworkWidth) / 2,
        top: top + (height - artworkHeight) / 2,
        width: artworkWidth,
        height: artworkHeight
    };
}

async function drawOriginalPdfPage(pdf, proofPage, page, position, degrees) {
    const { source, box, rotation } = page;
    if (!source.node.Contents()) return; // A valid blank PDF page may have no content stream.
    const embedded = await pdf.embedPage(source, {
        left: box.x, bottom: box.y, right: box.x + box.width, top: box.y + box.height
    });
    const { x, y, width, height } = position;
    switch (rotation) {
        case 90:
            proofPage.drawPage(embedded, { x, y: y + height, width: height, height: width, rotate: degrees(-90) });
            break;
        case 180:
            proofPage.drawPage(embedded, { x: x + width, y: y + height, width, height, rotate: degrees(180) });
            break;
        case 270:
            proofPage.drawPage(embedded, { x: x + width, y, width: height, height: width, rotate: degrees(90) });
            break;
        default:
            proofPage.drawPage(embedded, position);
    }
}

export async function printProof() {
    if (prepared) return;
    const restore = [];
    try {
        prepareProof();
        const sheet = document.querySelector(".proof-sheet");
        if (!sheet) throw new Error("The proof sheet is not available.");

        const [{ PDFDocument, PDFName, PDFObjectCopier, degrees }, { layoutPdfPages }] =
            await Promise.all([loadPdfLib(), pdfModule()]);
        await document.fonts?.ready;
        prepareProof();
        const overlays = await prepareOriginalPages(sheet, PDFDocument, layoutPdfPages, restore);
        const sheetRect = sheet.getBoundingClientRect();
        const artwork = [...overlays].map(([element, original]) => ({
            ...original, rect: artworkRect(element, original.jpeg)
        }));
        const proofBytes = await snapshotProof(sheet, overlays);

        const pdf = await PDFDocument.create();
        const pageWidth = 297 / 25.4 * 72;
        const pageHeight = 210 / 25.4 * 72;
        const margin = 5 / 25.4 * 72;
        const scale = Math.min((pageWidth - margin * 2) / sheetRect.width,
            (pageHeight - margin * 2) / sheetRect.height);
        const drawWidth = sheetRect.width * scale;
        const drawHeight = sheetRect.height * scale;
        const offsetX = (pageWidth - drawWidth) / 2;
        const offsetTop = (pageHeight - drawHeight) / 2;
        const proofPage = pdf.addPage([pageWidth, pageHeight]);
        proofPage.drawImage(await pdf.embedPng(proofBytes), {
            x: offsetX, y: offsetTop, width: drawWidth, height: drawHeight
        });

        const jpegCache = new Map();
        const intentKey = PDFName.of("OutputIntents");
        for (const original of artwork) {
            const rect = original.rect;
            if (rect.width <= 0 || rect.height <= 0) continue;
            const position = {
                x: offsetX + (rect.left - sheetRect.left) * scale,
                y: pageHeight - offsetTop - (rect.top + rect.height - sheetRect.top) * scale,
                width: rect.width * scale,
                height: rect.height * scale
            };

            if (original.page) {
                const source = original.document;
                const intent = source.catalog.get(intentKey);
                if (intent && !pdf.catalog.has(intentKey))
                    pdf.catalog.set(intentKey, PDFObjectCopier.for(source.context, pdf.context).copy(intent));
                await drawOriginalPdfPage(pdf, proofPage, original.page, position, degrees);
            } else {
                if (!jpegCache.has(original.jpeg)) {
                    const response = await fetchLocalAsset(original.jpeg, true);
                    jpegCache.set(original.jpeg, await pdf.embedJpg(await response.arrayBuffer()));
                }
                proofPage.drawImage(jpegCache.get(original.jpeg), position);
            }
        }

        const bytes = await pdf.save();
        const url = URL.createObjectURL(new Blob([bytes], { type: "application/pdf" }));
        const link = document.createElement("a");
        link.href = url;
        const requestNumber = sheet.dataset.requestNumber || "sales-request";
        link.download = `proof-${requestNumber.replace(/[^a-zA-Z0-9_-]/g, "_")}-cmyk.pdf`;
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
    } finally {
        finishProof();
        restore.reverse().forEach(restoreContainer => restoreContainer());
    }
}

export function unregisterProofPrint() {
    if (registered) {
        window.removeEventListener("beforeprint", prepareProof);
        window.removeEventListener("afterprint", finishProof);
        registered = false;
    }
    finishProof();
}
