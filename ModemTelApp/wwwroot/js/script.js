/** Global Variables & State **/

let CurrentRoute = null;
let isAskingToLeave = false;
let sidebarTip = null;

let ModemsList = null;
let PhoneNumbersList = null;
let PlansList = null;

let modemsListError = null;
let modemsRequestId = 0;
let modemsLiveVersion = 0;
let phoneNumbersListError = null;
let plansListError = null;
const PlanCallEndings = new Map();

/** Constants **/

const DashboardPages = {};
const DefaultPageName = "overview";
const SidebarStorageKey = "modemtel_sidebar";
const NarrowScreen = window.matchMedia("(max-width: 991.98px)");

/** Element Selectors **/

const dashboardRoot = $(document.documentElement);
const sidebar = $("#sidebar");
const menuButton = $("#menuButton");
const sidebarBackdrop = $("#sidebarBackdrop");
const topbarTitle = $("#topbarTitle");
const mainContent = $("#mainContent");
const signedInUser = $("#signedInUser");
const activeCallsCount = $("#activeCallsCount");

/** API Functions **/

function FetchCurrentUserFromAPI() {
	return sendDashboardRequest("GET", "/app/me");
}

function FetchModemsFromAPI() {
	return sendDashboardRequest("POST", "/app/modems");
}

function FetchPhoneNumbersFromAPI() {
	return sendDashboardRequest("GET", "/app/phone-numbers");
}

function FetchPlansFromAPI() {
	return sendDashboardRequest("GET", "/app/plans");
}

/** Functions **/

// Shared Data
async function loadModems() {
	const requestId = ++modemsRequestId;
	const liveVersion = modemsLiveVersion;
	try {
		const modems = await FetchModemsFromAPI();
		if (requestId !== modemsRequestId) return;
		if (liveVersion !== modemsLiveVersion) {
			await loadModems();
			return;
		}
		ModemsList = modems;
		modemsListError = null;
	} catch (error) {
		if (requestId !== modemsRequestId) return;
		modemsListError = error;
	}
	$(document).trigger("data:modems");
}

async function loadPhoneNumbers() {
	try {
		PhoneNumbersList = await FetchPhoneNumbersFromAPI();
		phoneNumbersListError = null;
	} catch (error) {
		phoneNumbersListError = error;
	}
	$(document).trigger("data:numbers");
}

async function loadPlans() {
	try {
		PlansList = await FetchPlansFromAPI();
		plansListError = null;
	} catch (error) {
		plansListError = error;
	}
	$(document).trigger("data:plans");
}

async function loadCurrentUser() {
	try {
		const user = await FetchCurrentUserFromAPI();
		signedInUser.text(user.email).prop("hidden", false);
	} catch {
		signedInUser.prop("hidden", true);
	}
}

function loadSharedData() {
	loadModems();
	loadPhoneNumbers();
	loadPlans();
}

function replaceInList(list, item, key) {
	if (list === null) return null;
	const index = list.findIndex((current) => current[key] === item[key]);
	return index === -1 ? [...list, item] : list.map((current, position) => (position === index ? item : current));
}

function findModem(imei) {
	return ModemsList?.find((modem) => modem.imei === imei) ?? null;
}

function findPhoneNumber(id) {
	return PhoneNumbersList?.find((phoneNumber) => phoneNumber.id === id) ?? null;
}

function findPlanItem(phoneNumberId) {
	return PlansList?.find((item) => item.phoneNumberId === phoneNumberId) ?? null;
}

function setPlanItem(item) {
	PlansList = replaceInList(PlansList ?? [], item, "phoneNumberId");
	$(document).trigger("data:plans");
}

function setPlanCallEnding(ending) {
	PlanCallEndings.set(ending.callId, ending);
	$(document).trigger("data:modems");
}

function updateActiveCallsCount() {
	const count = (ModemsList ?? []).filter((modem) => modem.currentCall).length;
	activeCallsCount.prop("hidden", count === 0).text(count).attr("aria-label", pluralize(count, "active call"));
}

// Navigation
function registerDashboardPage(name, page) {
	DashboardPages[name] = page;
}

function parseRoute(hash) {
	const [name, ...params] = hash
		.replace(/^#/, "")
		.split("/")
		.filter((part) => part !== "")
		.map(decodeRoutePart);
	return DashboardPages[name] ? { name, params } : { name: DefaultPageName, params: [] };
}

function decodeRoutePart(part) {
	try {
		return decodeURIComponent(part);
	} catch {
		return part;
	}
}

function getRouteHash(route) {
	return `#${[route.name, ...route.params].map(encodeURIComponent).join("/")}`;
}

function goToRoute(name, ...params) {
	window.location.hash = getRouteHash({ name, params });
}

function hasUnsavedPageChanges(nextRoute = null) {
	if (CurrentRoute === null) return false;
	return DashboardPages[CurrentRoute.name].hasUnsavedChanges?.(nextRoute) ?? false;
}

async function confirmLeavingChanges() {
	const dialog = new BootstrapConfirmDialog({
		title: "Leave without saving?",
		message: "You have changes that are not saved. They will be lost.",
		confirmText: "Leave",
		cancelText: "Keep editing",
		confirmButtonClass: "btn-danger",
	});
	return dialog.show();
}

async function handleRouteChange() {
	if (isAskingToLeave) {
		window.history.replaceState(null, "", getRouteHash(CurrentRoute));
		return;
	}

	const nextRoute = parseRoute(window.location.hash);
	if (CurrentRoute !== null && getRouteHash(nextRoute) === getRouteHash(CurrentRoute)) return;

	if (hasUnsavedPageChanges(nextRoute)) {
		window.history.replaceState(null, "", getRouteHash(CurrentRoute));
		isAskingToLeave = true;
		const canLeave = await confirmLeavingChanges();
		isAskingToLeave = false;
		if (!canLeave) return;
		window.history.pushState(null, "", getRouteHash(nextRoute));
	}

	showRoute(nextRoute);
}

function showRoute(route) {
	const previousRoute = CurrentRoute;
	const page = DashboardPages[route.name];
	CurrentRoute = route;

	if (previousRoute !== null && previousRoute.name !== route.name) DashboardPages[previousRoute.name].hide?.();

	$(".mt-page").each((index, element) => {
		$(element).prop("hidden", element.id !== page.elementId);
	});
	$("[data-nav]").each((index, element) => {
		const isActive = element.dataset.nav === route.name;
		$(element).toggleClass("active", isActive);
		if (isActive) {
			element.setAttribute("aria-current", "page");
		} else {
			element.removeAttribute("aria-current");
		}
	});

	topbarTitle.text(page.title);
	document.title = `${page.title} | ModemTel`;
	page.show(route.params, previousRoute);
	closeSidebar();

	const isSameItem = previousRoute !== null && previousRoute.name === route.name && previousRoute.params[0] === route.params[0];
	if (previousRoute !== null && !isSameItem) {
		window.scrollTo(0, 0);
		mainContent.trigger("focus");
	}
}

function isSidebarCollapsed() {
	return !NarrowScreen.matches && dashboardRoot.hasClass("mt-nav-collapsed");
}

function updateMenuButton() {
	const isExpanded = NarrowScreen.matches ? dashboardRoot.hasClass("mt-nav-open") : !isSidebarCollapsed();
	menuButton.attr("aria-expanded", String(isExpanded));
}

function toggleSidebarCollapsed() {
	const isCollapsed = !dashboardRoot.hasClass("mt-nav-collapsed");
	dashboardRoot.toggleClass("mt-nav-collapsed", isCollapsed);
	hideSidebarTip();
	updateMenuButton();
	try {
		window.localStorage.setItem(SidebarStorageKey, isCollapsed ? "collapsed" : "expanded");
	} catch {
		return;
	}
}

function showSidebarTip(link) {
	hideSidebarTip();
	if (!isSidebarCollapsed()) return;
	const box = link.getBoundingClientRect();
	const label = $(link).attr("data-tip");
	sidebarTip = $("<div>", { class: "mt-tip", "aria-hidden": "true" })
		.text(label)
		.css({ left: box.right + 12, top: box.top + box.height / 2 })
		.appendTo("body");
}

function hideSidebarTip() {
	sidebarTip?.remove();
	sidebarTip = null;
}

function openSidebar() {
	dashboardRoot.addClass("mt-nav-open");
	updateMenuButton();
	sidebar.find("a").first().trigger("focus");
}

function closeSidebar() {
	if (!dashboardRoot.hasClass("mt-nav-open")) return;
	dashboardRoot.removeClass("mt-nav-open");
	updateMenuButton();
	menuButton.trigger("focus");
}

function bindSidebar() {
	menuButton.on("click", () => {
		if (!NarrowScreen.matches) {
			toggleSidebarCollapsed();
		} else if (dashboardRoot.hasClass("mt-nav-open")) {
			closeSidebar();
		} else {
			openSidebar();
		}
	});
	sidebarBackdrop.on("click", closeSidebar);
	sidebar.on("click", "a", closeSidebar);
	$(document).on("keydown", (event) => {
		if (event.key !== "Escape") return;
		hideSidebarTip();
		closeSidebar();
	});
	sidebar.on("mouseenter focusin", "[data-tip]", (event) => showSidebarTip(event.currentTarget));
	sidebar.on("mouseleave focusout click", "[data-tip]", hideSidebarTip);
	NarrowScreen.addEventListener("change", () => {
		dashboardRoot.removeClass("mt-nav-open");
		hideSidebarTip();
		updateMenuButton();
	});
}

function bindDialogs() {
	$(document).on("show.bs.modal", (event) => $(event.target).data("isOpening", true));
	$(document).on("shown.bs.modal", (event) => {
		const modal = $(event.target);
		modal.data("isOpening", false);
		if (modal.data("isCloseWanted")) bootstrap.Modal.getInstance(event.target).hide();
	});
	$(document).on("hidden.bs.modal", (event) => $(event.target).data("isCloseWanted", false));
	$(document).on("click", '.modal [data-bs-dismiss="modal"], .modal [data-confirm-result]', (event) => {
		const modal = $(event.target).closest(".modal");
		if (modal.data("isOpening")) modal.data("isCloseWanted", true);
	});
}

function bindNavigation() {
	window.addEventListener("hashchange", handleRouteChange);
	window.addEventListener("beforeunload", (event) => {
		if (!isLeavingForSignIn && hasUnsavedPageChanges()) event.preventDefault();
	});
	$("#skipLink").on("click", (event) => {
		event.preventDefault();
		mainContent.trigger("focus");
	});
	$(document).on("click", "tr[data-open]", (event) => {
		if ($(event.target).closest("a, button, input, select").length > 0) return;
		if (window.getSelection().toString() !== "") return;
		$(event.currentTarget).find("[data-open-trigger]")[0]?.click();
	});
}

function bindSharedData() {
	$(document).on("live:hello", loadSharedData);
	$(document).on("live:modem.updated", (event, modem) => {
		modemsLiveVersion++;
		ModemsList = replaceInList(ModemsList, modem, "imei");
		$(document).trigger("data:modems");
	});
	$(document).on("live:number.updated", (event, phoneNumber) => {
		PhoneNumbersList = replaceInList(PhoneNumbersList, phoneNumber, "id");
		$(document).trigger("data:numbers");
	});
	$(document).on("live:number.deleted", (event, data) => {
		PhoneNumbersList = PhoneNumbersList?.filter((phoneNumber) => phoneNumber.id !== data.id) ?? null;
		$(document).trigger("data:numbers");
	});
	$(document).on("live:number.updated live:number.deleted", loadPlans);
	$(document).on("live:plan.updated", (event, item) => setPlanItem(item));
	$(document).on("live:plan.call_ending", (event, ending) => setPlanCallEnding(ending));
	$(document).on("data:modems", updateActiveCallsCount);
}

/** Init **/

function initDashboardShell() {
	bindSidebar();
	bindDialogs();
	updateMenuButton();
	bindNavigation();
	bindSharedData();
}

function startDashboard() {
	loadCurrentUser();
	loadSharedData();
	handleRouteChange();
}
