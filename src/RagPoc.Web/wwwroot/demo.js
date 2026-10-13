// Small browser helpers for the demo portal (called from Blazor via IJSRuntime).
window.ragDemo = {
    // Scrolls an element into the middle of its scroll container (used to jump to a passage in the document viewer).
    scrollIntoView(id) {
        const element = document.getElementById(id);
        if (element) {
            element.scrollIntoView({ block: "center", behavior: "smooth" });
        }
    },

    focus(id) {
        document.getElementById(id)?.focus();
    },
};

// Press "/" anywhere (outside a text field) to jump to the search box, like GitHub or YouTube.
document.addEventListener("keydown", (event) => {
    if (event.key !== "/" || event.ctrlKey || event.metaKey || event.altKey) {
        return;
    }

    const target = event.target;
    if (target && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))) {
        return;
    }

    const box = document.getElementById("demo-search") ?? document.getElementById("assistant-input");
    if (box) {
        event.preventDefault();
        box.focus();
        box.select?.();
    }
});
