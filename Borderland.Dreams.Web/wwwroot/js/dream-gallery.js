document.querySelectorAll("[data-dream-gallery]").forEach(gallery => {
    const mainImage = gallery.querySelector("[data-gallery-main]");
    const thumbnails = Array.from(gallery.querySelectorAll("[data-gallery-thumbnail]"));
    const opener = gallery.querySelector("[data-gallery-open-full]");
    let activeIndex = 0;

    // Shows the selected image and points the full size link at its original file,
    // so the link always opens the image currently on screen.
    function selectImage(index) {
        activeIndex = (index + thumbnails.length) % thumbnails.length;
        const thumbnail = thumbnails[activeIndex];
        mainImage.src = thumbnail.dataset.mainSrc;
        mainImage.alt = thumbnail.dataset.imageAlt;
        opener.href = thumbnail.dataset.fullSrc;
        thumbnails.forEach((item, itemIndex) =>
            item.setAttribute("aria-pressed", String(itemIndex === activeIndex)));
    }

    thumbnails.forEach((thumbnail, index) =>
        thumbnail.addEventListener("click", () => selectImage(index)));

    gallery.querySelector("[data-gallery-previous]")?.addEventListener("click", () =>
        selectImage(activeIndex - 1));
    gallery.querySelector("[data-gallery-next]")?.addEventListener("click", () =>
        selectImage(activeIndex + 1));

    gallery.addEventListener("keydown", event => {
        if (event.key === "ArrowLeft") {
            event.preventDefault();
            selectImage(activeIndex - 1);
        } else if (event.key === "ArrowRight") {
            event.preventDefault();
            selectImage(activeIndex + 1);
        }
    });

    mainImage.alt = thumbnails[activeIndex].dataset.imageAlt;
});