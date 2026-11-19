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

    // Long text is never sent to the server with input events: Blazor puts the whole field value in every event
    // message, which fails above the connection's 32 KB message limit. Instead the server reads the text as a stream
    // (returned to .NET as an IJSStreamReference) when it needs it.
    readText(id) {
        return new TextEncoder().encode(document.getElementById(id)?.value ?? "");
    },

    // Sets a text area's content from the server (a loaded file or sample) and refreshes its character count.
    setText(id, value) {
        const box = document.getElementById(id);
        if (box) {
            box.value = value;
            box.ragDemoUpdate?.();
        }
    },

    // Shows a text area's character count in a label and, when dotNet is given, calls dotNet[method]() after a pause in
    // typing, so the server can read the new text with readText.
    watchText(id, labelId, dotNet, method, delay) {
        const box = document.getElementById(id);
        if (!box) {
            return;
        }

        const update = () => {
            const label = document.getElementById(labelId);
            if (label) {
                label.textContent = `${box.value.length.toLocaleString("en-US")} chars`;
            }
        };

        let timer;
        box.ragDemoUpdate = update;
        box.addEventListener("input", () => {
            update();
            if (dotNet) {
                clearTimeout(timer);
                timer = setTimeout(() => dotNet.invokeMethodAsync(method).catch(() => { }), delay);
            }
        });
        update();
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
