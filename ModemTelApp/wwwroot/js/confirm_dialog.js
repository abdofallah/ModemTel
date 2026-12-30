class BootstrapConfirmDialog {
	constructor(options = {}) {
		this.options = Object.assign(
			{
				title: "Confirm",
				message: "Do you want to continue?",
				confirmText: "Confirm",
				cancelText: "Cancel",
				confirmButtonClass: "btn-primary",
				cancelButtonClass: "btn-secondary",
			},
			options,
		);

		this.modalId = `bootstrapConfirmDialog${Math.random().toString(36).slice(2, 11)}`;
		this.createModal();
	}

	createModal() {
		this.element = $(`
            <div class="modal fade" id="${this.modalId}" tabindex="-1" aria-labelledby="${this.modalId}-title" aria-describedby="${this.modalId}-message" aria-hidden="true">
                <div class="modal-dialog modal-dialog-centered">
                    <div class="modal-content">
                        <div class="modal-header">
                            <h2 class="modal-title" id="${this.modalId}-title"></h2>
                        </div>
                        <div class="modal-body" id="${this.modalId}-message"></div>
                        <div class="modal-footer">
                            <button type="button" class="btn" data-confirm-result="false"></button>
                            <button type="button" class="btn" data-confirm-result="true"></button>
                        </div>
                    </div>
                </div>
            </div>
        `);

		this.element.find(".modal-title").text(this.options.title);
		this.element.find(".modal-body").text(this.options.message);
		this.element.find('[data-confirm-result="false"]').addClass(this.options.cancelButtonClass).text(this.options.cancelText);
		this.element.find('[data-confirm-result="true"]').addClass(this.options.confirmButtonClass).text(this.options.confirmText);

		$("body").append(this.element);
		this.modal = new bootstrap.Modal(this.element[0], { backdrop: "static" });
	}

	show() {
		return new Promise((resolve) => {
			let confirmed = false;

			this.element.find("[data-confirm-result]").on("click", (event) => {
				confirmed = $(event.currentTarget).attr("data-confirm-result") === "true";
				this.modal.hide();
			});

			this.element.on("shown.bs.modal", () => {
				this.element.find('[data-confirm-result="false"]').trigger("focus");
			});

			this.element.on("hidden.bs.modal", () => {
				this.modal.dispose();
				this.element.remove();
				resolve(confirmed);
			});

			this.modal.show();
		});
	}
}
