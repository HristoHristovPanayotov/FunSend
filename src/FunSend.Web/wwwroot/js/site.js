// The little behaviour the pages need. Everything else is server rendered.
(function () {
    "use strict";

    // Collapsing navigation on narrow screens.
    var toggle = document.querySelector(".nav-toggle");
    var nav = document.querySelector(".site-nav");

    if (toggle && nav) {
        toggle.addEventListener("click", function () {
            var open = nav.classList.toggle("open");
            toggle.setAttribute("aria-expanded", String(open));
        });
    }

    // Forms that ask before doing something irreversible. The question used
    // to sit in an onsubmit attribute on each form, which a Content-Security
    // -Policy without unsafe-inline refuses to run - and it would have failed
    // silently, submitting without asking.
    document.addEventListener("submit", function (event) {
        var form = event.target;

        if (!form.hasAttribute || !form.hasAttribute("data-confirm")) {
            return;
        }

        if (!window.confirm(form.getAttribute("data-confirm"))) {
            event.preventDefault();
        }
    });

    // The upload form needs the length of the video, which only the browser
    // knows before the file is sent. The server validates it again.
    var fileInput = document.querySelector("[data-video-input]");
    var durationInput = document.querySelector("[data-video-duration]");
    var durationNote = document.querySelector("[data-duration-note]");

    if (fileInput && durationInput) {
        fileInput.addEventListener("change", function () {
            var file = fileInput.files && fileInput.files[0];

            if (!file) {
                durationInput.value = "";
                return;
            }

            var probe = document.createElement("video");
            probe.preload = "metadata";
            probe.onloadedmetadata = function () {
                var seconds = Math.round(probe.duration || 0);
                durationInput.value = seconds > 0 ? seconds : "";

                if (durationNote) {
                    durationNote.textContent = seconds > 0
                        ? "Length read: " + seconds + " s"
                        : "The length could not be read from this file.";
                }

                URL.revokeObjectURL(probe.src);
            };
            probe.src = URL.createObjectURL(file);
        });
    }
})();
