document.querySelectorAll("[data-dream-image-editor]").forEach(editor => {
    const form = editor.closest("form");
    const fileInput = editor.querySelector("[data-new-images]");
    const list = editor.querySelector("[data-image-edit-list]");
    const message = editor.querySelector("[data-image-editor-message]");
    const maxImagesPerDream = 10;
    let files = [];

    function syncOrder() {
        const cards = Array.from(list.children);
        cards.forEach((card, index) => {
            card.querySelector('input[name="imageOrder"]').value = card.dataset.imageKey;
            card.querySelector("[data-image-up]").disabled = index === 0;
            card.querySelector("[data-image-down]").disabled = index === cards.length - 1;
        });

        message.textContent = cards.length > maxImagesPerDream
            ? `A Dream can have at most ${maxImagesPerDream} images. Remove ${cards.length - maxImagesPerDream} image(s) before saving.`
            : "";
    }

    function rebuildFileInput() {
        const oldFiles = files;
        const newCards = Array.from(list.children).filter(card => card.dataset.fileIndex !== undefined);
        files = newCards.map(card => oldFiles[Number(card.dataset.fileIndex)]);

        const transfer = new DataTransfer();
        files.forEach(file => transfer.items.add(file));
        fileInput.files = transfer.files;

        newCards.forEach((card, index) => {
            card.dataset.fileIndex = String(index);
            card.dataset.imageKey = `new:${index}`;
        });
        syncOrder();
    }

    function createNewCard(file, index) {
        const card = document.createElement("div");
        card.className = "dream-image-edit-item";
        card.dataset.fileIndex = String(index);
        card.dataset.imageKey = `new:${index}`;

        const hidden = document.createElement("input");
        hidden.type = "hidden";
        hidden.name = "imageOrder";
        hidden.value = card.dataset.imageKey;
        card.append(hidden);

        const image = document.createElement("img");
        image.src = URL.createObjectURL(file);
        image.alt = file.name;
        card.dataset.previewUrl = image.src;
        card.append(image);

        const controls = document.createElement("div");
        controls.className = "dream-image-edit-controls";
        [
            ["Move up", "data-image-up", "btn-outline-secondary"],
            ["Move down", "data-image-down", "btn-outline-secondary"],
            ["Remove", "data-image-remove", "btn-outline-danger"]
        ].forEach(([label, action, style]) => {
            const button = document.createElement("button");
            button.type = "button";
            button.className = `btn btn-sm ${style}`;
            button.textContent = label;
            button.setAttribute(action, "");
            button.setAttribute("aria-label", label === "Remove" ? `Remove ${file.name}` : `${label} ${file.name}`);
            controls.append(button);
        });
        card.append(controls);
        return card;
    }

    function removeCard(card) {
        if (card.dataset.previewUrl)
            URL.revokeObjectURL(card.dataset.previewUrl);
        card.remove();
        rebuildFileInput();
    }

    fileInput.addEventListener("change", () => {
        const newlySelected = Array.from(fileInput.files);
        if (newlySelected.length === 0)
            return;

        const existingNewCards = Array.from(list.children)
            .filter(card => card.dataset.fileIndex !== undefined);
        const previousFiles = files;
        const allFiles = [...previousFiles, ...newlySelected];
        files = allFiles;

        const transfer = new DataTransfer();
        files.forEach(file => transfer.items.add(file));
        fileInput.files = transfer.files;

        existingNewCards.forEach(card => {
            const index = Number(card.dataset.fileIndex);
            card.dataset.fileIndex = String(index);
            card.dataset.imageKey = `new:${index}`;
        });
        newlySelected.forEach((file, index) =>
            list.append(createNewCard(file, previousFiles.length + index)));
        syncOrder();
    });

    list.addEventListener("click", event => {
        const button = event.target.closest("button");
        if (!button)
            return;

        const card = button.closest(".dream-image-edit-item");
        if (button.hasAttribute("data-image-remove")) {
            removeCard(card);
            return;
        }

        if (button.hasAttribute("data-image-up") && card.previousElementSibling)
            list.insertBefore(card, card.previousElementSibling);
        else if (button.hasAttribute("data-image-down") && card.nextElementSibling)
            list.insertBefore(card.nextElementSibling, card);
        else
            return;

        rebuildFileInput();
        card.querySelector("[data-image-up]").focus();
    });

    form.addEventListener("submit", syncOrder);
    syncOrder();
});
