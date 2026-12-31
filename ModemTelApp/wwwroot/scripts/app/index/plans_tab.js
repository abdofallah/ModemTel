/** Global Variables & State **/

let CurrentPlanNumberId = null;
let CurrentPlanView = "details";
let CurrentPlanRun = null;
let IsStartingPlanSync = false;
let IsSavingPlanCorrection = false;
let IsConfirmingPlanRenewal = false;

/** Constants **/

const PlanViews = ["details", "history", "setup"];

/** Element Selectors **/

const plansPage = $("#plansPage");

// List
const plansListView = plansPage.find("#plansListView");
const plansListElement = plansPage.find("#plansList");

// Manager
const planManagerView = plansPage.find("#planManagerView");
const planManagerName = plansPage.find("#planManagerName");
const planManagerState = plansPage.find("#planManagerState");
const planManagerMessage = plansPage.find("#planManagerMessage");
const planManagerBody = plansPage.find("#planManagerBody");
const planTabs = plansPage.find("#planTabs");
const planViewLinks = plansPage.find("[data-plan-view]");
const planDetailsPane = plansPage.find("#planDetailsPane");
const planHistoryPane = plansPage.find("#planHistoryPane");
const planSetupPane = plansPage.find("#planSetupPane");

// Details
const planStateNotice = plansPage.find("#planStateNotice");
const planSyncNote = plansPage.find("#planSyncNote");
const planBundles = plansPage.find("#planBundles");
const planServices = plansPage.find("#planServices");
const planFacts = plansPage.find("#planFacts");
const syncPlanButton = plansPage.find("#syncPlanButton");
const correctPlanButton = plansPage.find("#correctPlanButton");
const planRunCard = plansPage.find("#planRunCard");
const planRunBody = plansPage.find("#planRunBody");
const cancelPlanSyncButton = plansPage.find("#cancelPlanSyncButton");

// Correction Modal
const correctPlanModal = $("#correctPlanModal");
const correctPlanForm = correctPlanModal.find("#correctPlanForm");
const correctPlanFields = correctPlanModal.find("#correctPlanFields");
const correctPlanError = correctPlanModal.find("#correctPlanError");
const submitCorrectionButton = correctPlanModal.find("#submitCorrectionButton");

/** API Functions **/

function getPlanUrl(phoneNumberId, path = "") {
	return `/app/phone-numbers/${encodeURIComponent(phoneNumberId)}/plan${path}`;
}

function StartPlanSyncToAPI(phoneNumberId) {
	return sendDashboardRequest("POST", getPlanUrl(phoneNumberId, "/sync"));
}

function CorrectPlanToAPI(phoneNumberId, correction) {
	return sendDashboardRequest("POST", getPlanUrl(phoneNumberId, "/correction"), correction);
}

function ConfirmPlanRenewalToAPI(phoneNumberId) {
	return sendDashboardRequest("POST", getPlanUrl(phoneNumberId, "/confirm-renewal"));
}

function FetchPlanRunFromAPI(runId) {
	return sendDashboardRequest("GET", `/app/plan-runs/${encodeURIComponent(runId)}`);
}

function CancelPlanRunToAPI(runId) {
	return sendDashboardRequest("POST", `/app/plan-runs/${encodeURIComponent(runId)}/cancel`);
}

/** Functions **/

// List
function createPlanCardHtml(item) {
	const phoneNumber = findPhoneNumber(item.phoneNumberId);
	const numberText = phoneNumber === null ? "" : formatPhoneNumber(phoneNumber);
	const href = escapeHtml(getRouteHash({ name: "plans", params: [item.phoneNumberId] }));
	const head = `
		<div class="mt-card-head">
			<div class="min-w-0">
				<h2 class="mt-card-title mt-break"><a class="mt-card-link" href="${href}" data-key="${escapeHtml(item.phoneNumberId)}">${escapeHtml(item.phoneNumberName)}</a></h2>
				<p class="mt-card-note mt-break">${escapeHtml([item.plan?.name, numberText].filter(Boolean).join(", "))}</p>
			</div>
			${item.state ? `<div class="ms-auto">${planStatusBadgeHtml(item)}</div>` : ""}
		</div>`;
	if (item.plan === null || item.state === null) {
		const setupHref = escapeHtml(getRouteHash({ name: "plans", params: [item.phoneNumberId, "setup"] }));
		return `<li class="mt-card">${head}<div class="mt-card-body mt-stack"><span class="mt-soft">No plan yet. Calls and messages are not counted or limited.</span><div><a class="btn btn-secondary" href="${setupHref}">Set up a plan</a></div></div></li>`;
	}
	const { plan, state } = item;
	const bundles = state.bundles.map((bundle) => bundleMeterHtml(bundle, plan)).join("");
	return `
		<li class="mt-card">
			${head}
			<div class="mt-card-body mt-stack">
				${bundles || '<span class="mt-soft">Pay as you go, with no bundles.</span>'}
				${state.credit === null ? "" : `<div class="mt-meter-row mb-0"><span>Credit</span><strong class="mt-num">${escapeHtml(formatMoney(state.credit, state.currency))}</strong></div>`}
			</div>
			<div class="mt-card-foot mt-soft mt-small"><span>${escapeHtml(getPlanRenewalText(plan, state))}</span><span class="ms-auto">${escapeHtml(getPlanSyncText(state))}</span></div>
		</li>`;
}

function fillPlansList() {
	if (PlansList === null) {
		setHtml(plansListElement, `<div class="mt-card">${plansListError === null ? skeletonHtml(6) : errorStateHtml("SIM plans could not be loaded", plansListError)}</div>`);
		return;
	}
	setHtml(
		plansListElement,
		PlansList.length === 0
			? `<div class="mt-card">${stateHtml({ icon: "sim", title: "No phone numbers yet", text: "A plan belongs to a phone number. Add the number of your SIM card first.", actionHtml: '<a class="btn btn-primary" href="#numbers/new">Add number</a>' })}</div>`
			: `<ul class="mt-plan-grid">${PlansList.map(createPlanCardHtml).join("")}</ul>`,
	);
}

// Details
function getPlanRenewalNoticeHtml({ plan, state, phoneNumberId }) {
	const canCheck = plan.syncMethods.length > 0;
	const setupHref = escapeHtml(getRouteHash({ name: "plans", params: [phoneNumberId, "setup", "check"] }));
	const check = canCheck ? `<button type="button" class="btn btn-secondary btn-sm" data-renewal-check data-key="renewal-check" ${state.sync.isRunning ? "disabled" : ""}>Check the balance</button>` : `<a class="btn btn-secondary btn-sm" href="${setupHref}" data-key="renewal-setup">Set up a balance check</a>`;
	return noticeHtml(
		"danger",
		"warning",
		`<strong>ModemTel cannot tell if this plan has renewed.</strong> ${escapeHtml(toSentence(state.message))}
		<div class="mt-chips mt-2">${check}<button type="button" class="btn btn-secondary btn-sm" data-confirm-renewal data-key="confirm-renewal" ${IsConfirmingPlanRenewal ? "disabled" : ""}>It has renewed</button></div>`,
	);
}

function getPlanNoticeHtml(item) {
	const { plan, state } = item;
	const message = escapeHtml(toSentence(state.message));
	if (state.isRenewalUnconfirmed) return getPlanRenewalNoticeHtml(item);
	if (state.status === "Stopped") return noticeHtml("danger", "warning", message);
	if (state.status === "Low") return noticeHtml("warning", "warning", message);
	if (state.status === "NotLimited") return noticeHtml("info", "info", message || "Nothing is being limited.");
	if (!plan.isEnabled) return noticeHtml("info", "info", "ModemTel counts this plan but does not stop anything when it runs out.");
	return "";
}

function getSyncProblemHtml({ plan, state }) {
	if (state.sync.code === null || state.sync.isRunning || plan.syncMethods.length === 0) return "";
	const { code, message, failures, isPartial } = state.sync;
	const reason = escapeHtml(toSentence(message || PlanRunCodeTexts[code]));
	const result = isPartial === false ? ", so nothing was changed" : "";
	if (isPartial) return noticeHtml("warning", "warning", `The last balance check worked only partly. ${reason}`);
	if (failures === 0) return noticeHtml("info", "info", `The last balance check stopped early${result}. ${reason}`);
	return noticeHtml("warning", "warning", `The last balance check did not work${result}. ${reason}`);
}

function createBundleDetailsHtml(bundle, plan) {
	const amount = (value) => escapeHtml(formatPlanAmount(value, bundle.unit, plan.dataUnitBase));
	const notes = [];
	if (bundle.isLimitedToApps) notes.push("Only for selected apps, so the data proxy does not use it");
	if (bundle.used !== null) notes.push(`${amount(bundle.used)} used`);
	if (bundle.rolledOver > 0) notes.push(`${amount(bundle.rolledOver)} kept from the last cycle`);
	if (bundle.expiresAt !== null) notes.push(`${bundle.isExpired ? "Ended" : "Ends"} ${escapeHtml(formatDateTime(bundle.expiresAt))}`);
	if (bundle.operatorAtSync !== null && bundle.countedAtSync !== null) notes.push(`At the last check the operator said ${amount(bundle.operatorAtSync)} left, ModemTel had counted ${amount(bundle.countedAtSync)}`);
	return `<div>${bundleMeterHtml(bundle, plan)}<div class="mt-soft mt-small mt-1">${notes.join(". ")}</div></div>`;
}

function planServiceBadgesHtml(plan, state, name) {
	const service = state[name];
	if (service.localUsedUp) return statusBadgeHtml(PlanLocalUseLabels[name], service.localUsedUp);
	if (plan.isEnabled && isPayingAfterBundles(service)) return badgeHtml("Pay as you go", "warning");
	const status = !plan.isEnabled && service.status === "Low" ? badgeHtml("Needs attention", "warning") : statusBadgeHtml(PlanStatusLabels, service.status);
	return `${service.isPayAsYouGo ? badgeHtml("Pay as you go") : ""}${status}`;
}

function fillPlanDetails(item) {
	const { plan, state } = item;
	const isRunning = state.sync.isRunning || CurrentPlanRun?.status === "Running";
	const notices = [getPlanNoticeHtml(item), getSyncProblemHtml(item)].join("");
	setHtml(planStateNotice, notices);
	planStateNotice.addClass("mt-stack").prop("hidden", notices === "");
	planSyncNote.text(getPlanSyncText(state));
	setHtml(
		planBundles,
		`${state.bundles.map((bundle) => createBundleDetailsHtml(bundle, plan)).join("")}
		${state.credit === null && state.bundles.length > 0 ? "" : `<div class="mt-meter-row mb-0"><span>Credit on the SIM card</span><strong class="mt-num">${state.credit === null ? "Not known" : escapeHtml(formatMoney(state.credit, state.currency))}</strong></div>`}`,
	);
	setHtml(
		planServices,
		Object.entries(PlanServiceLabels)
			.map(
				([service, label]) => `
					<li>
						<div class="mt-list-main"><strong>${label}</strong><span class="mt-soft mt-small">${escapeHtml(state[service].message)}</span></div>
						${planServiceBadgesHtml(plan, state, service)}
					</li>`,
			)
			.join(""),
	);
	setHtml(
		planFacts,
		[
			factHtml("Name", escapeHtml(plan.name)),
			factHtml("Price", escapeHtml(formatMoney(plan.price, plan.currency))),
			factHtml("Started", escapeHtml(formatDateTime(state.cycleStart))),
			factHtml(plan.cycle.renewsAutomatically ? "Renews" : "Ends", escapeHtml(formatDateTime(state.cycleEnd, "No end date"))),
			factHtml("Extra cost in this cycle", escapeHtml(formatMoney(state.spent, state.currency))),
			factHtml("Last balance check", escapeHtml(formatDateTime(state.sync.lastSuccessAt, "Never"))),
		].join(""),
	);
	if (!IsStartingPlanSync) syncPlanButton.prop("disabled", isRunning || plan.syncMethods.length === 0);
	syncPlanButton.attr("title", plan.syncMethods.length === 0 ? "Set up a balance check first" : null);
}

function renderPlanRun() {
	const run = CurrentPlanRun;
	planRunCard.prop("hidden", run === null);
	if (run === null) return;
	cancelPlanSyncButton.prop("hidden", run.status !== "Running");
	setHtml(planRunBody, planRunHtml(run));
}

async function startPlanSync() {
	const id = CurrentPlanNumberId;
	IsStartingPlanSync = true;
	setButtonBusy(syncPlanButton, true);
	try {
		const run = await StartPlanSyncToAPI(id);
		if (id === CurrentPlanNumberId) {
			CurrentPlanRun = CurrentPlanRun?.id === run.id ? CurrentPlanRun : run;
			renderPlanRun();
		}
	} catch (error) {
		showError("The balance check could not start.", error);
	} finally {
		IsStartingPlanSync = false;
		setButtonBusy(syncPlanButton, false);
		renderPlansPage();
	}
}

async function confirmPlanRenewal() {
	const id = CurrentPlanNumberId;
	const isConfirmed = await new BootstrapConfirmDialog({
		title: "Has this plan renewed?",
		message: "ModemTel fills all bundles again and starts a new cycle now. If the operator has not renewed the plan, calls and data can cost extra.",
		confirmText: "Yes, it has renewed",
	}).show();
	if (!isConfirmed) return;

	IsConfirmingPlanRenewal = true;
	renderPlansPage();
	try {
		setPlanItem(await ConfirmPlanRenewalToAPI(id));
		showSuccess("A new cycle has started.");
	} catch (error) {
		showError("The renewal could not be confirmed.", error);
	} finally {
		IsConfirmingPlanRenewal = false;
		renderPlansPage();
	}
}

async function cancelPlanSync() {
	setButtonBusy(cancelPlanSyncButton, true);
	try {
		await CancelPlanRunToAPI(CurrentPlanRun.id);
	} catch (error) {
		showError("The balance check could not be stopped.", error);
	} finally {
		setButtonBusy(cancelPlanSyncButton, false);
	}
}

function updatePlanRun(run) {
	if (run.phoneNumberId !== CurrentPlanNumberId) return;
	if (run.isTest) {
		updatePlanTestRun(run);
		return;
	}
	CurrentPlanRun = run;
	renderPlansPage();
}

async function refreshPlanRuns() {
	for (const run of [CurrentPlanRun, getCurrentPlanTestRun()]) {
		if (run?.status !== "Running") continue;
		try {
			updatePlanRun(await FetchPlanRunFromAPI(run.id));
		} catch (error) {
			updatePlanRun({ ...run, status: "Failed", code: error.code, message: error.message });
		}
	}
}

// Correction
function getCorrectionUnit(bundle) {
	return bundle.kind === "Minutes" ? "Minutes" : bundle.kind === "Data" ? "MB" : "Messages";
}

function openPlanCorrection() {
	const { plan, state } = findPlanItem(CurrentPlanNumberId);
	const bundles = state.bundles.filter((bundle) => !bundle.isUnlimited && !bundle.isExpired);
	correctPlanFields.html(
		`${bundles
			.map((bundle, index) => {
				const unit = getCorrectionUnit(bundle);
				return `
					<div>
						<label class="form-label" for="correctBundle${index}">${escapeHtml(bundle.name)}, ${unit === "MB" ? "MB" : unit.toLowerCase()} left</label>
						<input type="number" class="form-control" id="correctBundle${index}" min="0" step="any" inputmode="decimal" data-bundle-id="${escapeHtml(bundle.id)}" data-unit="${unit}">
						<div class="form-text">Counted: ${escapeHtml(formatPlanAmount(bundle.remaining, bundle.unit, plan.dataUnitBase))}</div>
					</div>`;
			})
			.join("")}
		<div>
			<label class="form-label" for="correctCredit">Credit on the SIM card${state.currency ? `, ${escapeHtml(state.currency)}` : ""}</label>
			<input type="number" class="form-control" id="correctCredit" min="0" step="any" inputmode="decimal">
		</div>`,
	);
	correctPlanError.text("").removeClass("d-block");
	bootstrap.Modal.getOrCreateInstance(correctPlanModal[0]).show();
}

function getPlanCorrection() {
	const bundles = correctPlanFields
		.find("[data-bundle-id]")
		.toArray()
		.filter((input) => input.value !== "" || input.validity.badInput)
		.map((input) => ({ bundleId: input.dataset.bundleId, remaining: input.valueAsNumber, unit: input.dataset.unit }));
	const creditInput = correctPlanFields.find("#correctCredit")[0];
	const credit = creditInput.value === "" && !creditInput.validity.badInput ? null : creditInput.valueAsNumber;
	return { bundles: bundles, credit: credit, note: "" };
}

function getCorrectionError(correction) {
	const values = [...correction.bundles.map((bundle) => bundle.remaining), ...(correction.credit === null ? [] : [correction.credit])];
	if (values.length === 0) return "Fill in at least one field.";
	return values.every((value) => Number.isFinite(value) && value >= 0) ? null : "Use numbers from 0.";
}

async function savePlanCorrection() {
	if (IsSavingPlanCorrection) return;
	const id = CurrentPlanNumberId;
	const correction = getPlanCorrection();
	const problem = getCorrectionError(correction);
	correctPlanError.text(problem ?? "").toggleClass("d-block", problem !== null);
	if (problem !== null) return;

	IsSavingPlanCorrection = true;
	setButtonBusy(submitCorrectionButton, true);
	try {
		setPlanItem(await CorrectPlanToAPI(id, correction));
		IsSavingPlanCorrection = false;
		bootstrap.Modal.getInstance(correctPlanModal[0]).hide();
		showSuccess("Balance updated.");
	} catch (error) {
		correctPlanError.text(error.message).addClass("d-block");
	} finally {
		IsSavingPlanCorrection = false;
		setButtonBusy(submitCorrectionButton, false);
	}
}

// Page
function showPlanManagerMessage(html) {
	setHtml(planManagerMessage, html === "" ? "" : `<div class="mt-card">${html}</div>`);
	planManagerMessage.prop("hidden", html === "");
	planManagerBody.prop("hidden", html !== "");
}

function fillPlanManager() {
	const item = findPlanItem(CurrentPlanNumberId);
	planManagerName.text(item?.phoneNumberName ?? "SIM plan");
	setHtml(planManagerState, item?.state ? planStatusBadgeHtml(item) : "");
	if (item === null) {
		if (PlansList !== null) {
			showPlanManagerMessage(stateHtml({ icon: "sim", title: "Phone number not found", text: "It may have been deleted." }));
		} else {
			showPlanManagerMessage(plansListError === null ? skeletonHtml(6) : errorStateHtml("The plan could not be loaded", plansListError));
		}
		return;
	}
	showPlanManagerMessage("");

	const hasPlan = item.plan !== null;
	const view = hasPlan || CurrentPlanView === "history" ? CurrentPlanView : "setup";
	planTabs.prop("hidden", !hasPlan);
	planViewLinks.each((index, element) => {
		const linkView = element.dataset.planView;
		const isActive = linkView === view;
		$(element)
			.attr("href", getRouteHash({ name: "plans", params: linkView === "details" ? [CurrentPlanNumberId] : [CurrentPlanNumberId, linkView] }))
			.toggleClass("active", isActive)
			.attr("aria-current", isActive ? "page" : null);
	});
	planDetailsPane.prop("hidden", view !== "details");
	planHistoryPane.prop("hidden", view !== "history");
	planSetupPane.prop("hidden", view !== "setup");
	if (view === "details") {
		fillPlanDetails(item);
		renderPlanRun();
	}
	if (view === "setup") fillPlanSetup(item);
}

function renderPlansPage() {
	if (CurrentRoute?.name !== "plans") return;
	if (CurrentPlanNumberId === null) {
		fillPlansList();
	} else {
		fillPlanManager();
	}
}

function showPlansPage([id = null, view = "details", step = null]) {
	if (id !== CurrentPlanNumberId) {
		CurrentPlanRun = null;
		clearPlanSetup();
	}
	const isHistoryOpened = view === "history" && (id !== CurrentPlanNumberId || CurrentPlanView !== "history");
	CurrentPlanNumberId = id;
	CurrentPlanView = PlanViews.includes(view) ? view : "details";
	setPlanStep(step);
	plansListView.prop("hidden", id !== null);
	planManagerView.prop("hidden", id === null);
	renderPlansPage();
	if (isHistoryOpened) openPlanHistory();
}

function hidePlansPage() {
	CurrentPlanNumberId = null;
	CurrentPlanRun = null;
	clearPlanSetup();
	bootstrap.Modal.getInstance(correctPlanModal[0])?.hide();
}

function hasUnsavedPlanPageChanges(nextRoute) {
	if (nextRoute?.name === "plans" && nextRoute.params[0] === CurrentPlanNumberId) return false;
	return hasUnsavedPlanChanges();
}

function bindPlans() {
	$(document).on("data:plans data:numbers data:modems", renderPlansPage);
	$(document).on("live:plan.run", (event, run) => updatePlanRun(run));
	$(document).on("live:hello", refreshPlanRuns);
	plansListElement.add(planManagerMessage).on("click", '[data-action="retry"]', loadPlans);
	syncPlanButton.on("click", startPlanSync);
	cancelPlanSyncButton.on("click", cancelPlanSync);
	planStateNotice.on("click", "[data-renewal-check]", startPlanSync);
	planStateNotice.on("click", "[data-confirm-renewal]", confirmPlanRenewal);
	correctPlanButton.on("click", openPlanCorrection);
	correctPlanForm.on("submit", (event) => {
		event.preventDefault();
		savePlanCorrection();
	});
	correctPlanModal.on("hide.bs.modal", (event) => {
		if (IsSavingPlanCorrection) event.preventDefault();
	});
}

/** Init **/

function initPlansTab() {
	registerDashboardPage("plans", { elementId: "plansPage", title: "SIM plans", show: showPlansPage, hide: hidePlansPage, hasUnsavedChanges: hasUnsavedPlanPageChanges });
	bindPlans();
}
