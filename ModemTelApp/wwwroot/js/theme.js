const ThemeStorageKey = "modemtel_theme";

function getCurrentTheme() {
	return document.documentElement.getAttribute("data-bs-theme") === "light" ? "light" : "dark";
}

function applyTheme(theme) {
	document.documentElement.setAttribute("data-bs-theme", theme);
	$('meta[name="theme-color"]').attr("content", theme === "light" ? "#f8f6f4" : "#1a1a1a");
	$("#themeToggle").attr("aria-label", theme === "dark" ? "Switch to light theme" : "Switch to dark theme");
}

function storeTheme(theme) {
	try {
		window.localStorage.setItem(ThemeStorageKey, theme);
	} catch {
		return;
	}
}

function bindThemeToggle() {
	$("#themeToggle").on("click", () => {
		const nextTheme = getCurrentTheme() === "dark" ? "light" : "dark";
		applyTheme(nextTheme);
		storeTheme(nextTheme);
	});
}

$(document).ready(() => {
	applyTheme(getCurrentTheme());
	bindThemeToggle();
});
