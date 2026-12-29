// The links and URL fragments work on their own. Keep the current link visible
// as users scroll through the form, including after Blazor navigation.
customElements.define("job-editor-links", class extends HTMLElement {
    connectedCallback() {
        const page = this.closest(".job-edit-page");
        this.listeners = new AbortController();
        const { signal } = this.listeners;
        this.resize = new ResizeObserver(this.schedule);
        this.resize.observe(page);
        document.addEventListener("scroll", this.schedule, { capture: true, signal });
        page.addEventListener("focusin", this.schedule, { signal });
        page.addEventListener("focusout", this.schedule, { signal });
        // Two short sections can share the same final scroll position.
        this.addEventListener("click", this.schedule, { signal });
        window.addEventListener("hashchange", this.schedule, { signal });
        window.addEventListener("popstate", this.schedule, { signal });
        this.schedule();
    }

    disconnectedCallback() {
        this.listeners.abort();
        this.resize.disconnect();
        cancelAnimationFrame(this.frame);
        this.frame = null;
    }

    schedule = () => {
        if (this.frame) return;
        this.frame = requestAnimationFrame(() => {
            this.frame = null;
            this.updateSection();
        });
    };

    updateSection() {
        const links = this.querySelectorAll("a[href]");
        if (!links.length) return;

        // Follow the same offsets as fragment navigation, including the mobile summary.
        const first = document.getElementById(links[0].hash.slice(1));
        if (!first) return;
        const top = parseFloat(getComputedStyle(first).scrollMarginTop);
        const focused = document.activeElement;
        const focusBounds = focused.getBoundingClientRect();
        const atEnd = scrollY + innerHeight >= document.documentElement.scrollHeight - 1;
        let current = links[0];
        for (const link of links) {
            const section = document.getElementById(link.hash.slice(1));
            if (!section) continue;
            if (section.contains(focused) && focusBounds.top >= top && focusBounds.bottom < innerHeight) {
                current = link;
                break;
            }
            const bounds = section.getBoundingClientRect();
            if (bounds.top <= top + 32 || atEnd) current = link;
            if (atEnd && bounds.top >= top - 1 && link.hash === location.hash) break;
        }
        if (current === this.current) return;
        this.current?.removeAttribute("aria-current");
        current.setAttribute("aria-current", "location");
        this.current = current;

        const nav = this.getBoundingClientRect();
        const item = current.getBoundingClientRect();
        if (item.left < nav.left || item.right > nav.right) {
            this.scrollBy({ left: item.left - nav.left + (item.width - nav.width) / 2 });
        }
    }
});
