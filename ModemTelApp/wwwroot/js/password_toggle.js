function bindPasswordToggles() {
	$("[data-toggle-password]").on("click", (event) => {
		const button = $(event.currentTarget);
		const input = $(`#${event.currentTarget.dataset.togglePassword}`);
		const isShown = input.attr("type") === "text";
		input.attr("type", isShown ? "password" : "text");
		button.attr({ "aria-pressed": String(!isShown), "aria-label": isShown ? "Show password" : "Hide password" });
		button.find("use").attr("href", `/img/icons.svg#${isShown ? "show" : "hide"}`);
	});
}
