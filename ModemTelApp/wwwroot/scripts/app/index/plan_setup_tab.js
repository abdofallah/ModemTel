/** Global Variables & State **/

let PlanDraft = null;
let SavedPlanData = null;
let CurrentPlanStep = "included";
let PlanTemplatesList = null;
let planTemplatesError = null;
let renderedPlanStep = null;
let IsSavingPlan = false;

/** Constants **/

const PlanSteps = ["included", "limits", "check"];
const MaxPlanBundles = 20;
const PlanDestinationOptions = [
	{ value: "Local", label: "In this country" },
	{ value: "Any", label: "Everywhere" },
	{ value: "Countries", label: "Only some countries" },
];
const NewPlanBundles = {
	Minutes: { name: "Minutes", unit: "Minutes", roundingSeconds: 60 },
	Data: { name: "Data", unit: "GB", roundingSeconds: 60 },
	Sms: { name: "Messages", unit: "Messages", roundingSeconds: 60 },
};
const NewPlanData = {
	name: "",
	price: 0,
	currency: "",
	isEnabled: true,
	timeZone: null,
	cycle: { type: "Days", days: 28, startDate: null, startTime: "00:00", monthDay: 1, renewsAutomatically: true },
	dataUnitBase: 1024,
	bundles: [],
	payAsYouGo: { mode: "Off", calls: null, sms: null, data: null },
	rates: [],
	warningLevels: [80, 95],
	expiryWarningDays: 3,
	dataMargin: { percent: 5, megabytes: 100 },
	syncMethods: [],
	schedule: { everyHours: 0, afterUses: 0 },
	webhookUrl: null,
	notifyEmails: [],
};

/** Change Helpers **/

const PlanChanges = ChangesHelper.define({
	name: "text",
	price: "number",
	currency: "text",
	isEnabled: "boolean",
	timeZone: "text",
	cycle: "value",
	dataUnitBase: "number",
	bundles: "value",
	payAsYouGo: "value",
	rates: "value",
	warningLevels: "value",
	expiryWarningDays: "number",
	dataMargin: "value",
	syncMethods: "value",
	schedule: "value",
	webhookUrl: "text",
	notifyEmails: "value",
});

/** Element Selectors **/

const planStart = $("#planStart");
const planForm = $("#planForm");
const planStepLinks = planForm.find("[data-plan-step]");
const planFields = planForm.find("#planFields");
const planStepBody = planForm.find("#planStepBody");
const deletePlanButton = planForm.find("#deletePlanButton");
const nextPlanStepLink = planForm.find("#nextPlanStepLink");
const savePlanButton = planForm.find("#savePlanButton");

/** API Functions **/

function FetchPlanTemplatesFromAPI() {
	return sendDashboardRequest("GET", "/app/plan-templates");
}

function SavePlanToAPI(phoneNumberId, plan) {
	return sendDashboardRequest("PUT", getPlanUrl(phoneNumberId), plan);
}

function DeletePlanToAPI(phoneNumberId) {
	return sendDashboardRequest("DELETE", getPlanUrl(phoneNumberId));
}

/** Functions **/

// Draft
function getPlanValue(path) {
	return path.split(".").reduce((holder, key) => holder?.[key], PlanDraft);
}

function setPlanValue(path, value) {
	const keys = path.split(".");
	const last = keys.pop();
	keys.reduce((holder, key) => holder[key], PlanDraft)[last] = value;
}

function getTodayInputValue() {
	return toDateTimeInputValue(new Date()).slice(0, 10);
}

function startPlanDraft(plan, isNew) {
	PlanDraft = ChangesHelper.snapshot(plan);
	if (isNew) PlanDraft.cycle.startDate = getTodayInputValue();
	SavedPlanData = isNew ? null : ChangesHelper.snapshot(plan);
	renderedPlanStep = null;
}

function clearPlanSetup() {
	PlanDraft = null;
	SavedPlanData = null;
	renderedPlanStep = null;
	clearPlanTest();
}

function hasUnsavedPlanChanges() {
	if (PlanDraft === null) return false;
	return SavedPlanData === null || PlanChanges.compare(SavedPlanData, PlanDraft).hasChanges;
}

function updatePlanSaveButton() {
	if (!IsSavingPlan) savePlanButton.prop("disabled", !hasUnsavedPlanChanges());
}

// Fields
function getPlanFieldId(path) {
	return `planField-${path.replaceAll(".", "-")}`;
}

function planFieldHtml({ path, label, control, help = "", isWide = false }) {
	const id = getPlanFieldId(path);
	return `
		<div class="${isWide ? "mt-form-wide" : ""}">
			<label class="form-label" for="${id}">${escapeHtml(label)}</label>
			${control}
			<div class="invalid-feedback" id="${id}Error"></div>
			${help === "" ? "" : `<div class="form-text" id="${id}Help">${escapeHtml(help)}</div>`}
		</div>`;
}

function planInputAttributes(path, type, help = "") {
	const id = getPlanFieldId(path);
	return `id="${id}" data-plan-path="${path}" data-plan-type="${type}" aria-describedby="${help === "" ? "" : `${id}Help `}${id}Error"`;
}

function planTextHtml({ path, label, type = "text", inputType = "text", placeholder = "", help = "", isWide = false, attributes = "" }) {
	const savedValue = getPlanValue(path) ?? "";
	const value = Array.isArray(savedValue) ? savedValue.join(", ") : savedValue;
	const control = `<input type="${inputType}" class="form-control" ${planInputAttributes(path, type, help)} value="${escapeHtml(value)}" placeholder="${escapeHtml(placeholder)}" autocomplete="off" ${attributes}>`;
	return planFieldHtml({ path, label, control, help, isWide });
}

function planNumberHtml(options) {
	return planTextHtml({ ...options, type: "number", inputType: "number", attributes: `min="${options.min ?? 0}" step="${options.step ?? "1"}" inputmode="decimal"` });
}

function planSelectHtml({ path, label, options, type = "text", help = "", isStructural = false }) {
	const value = String(getPlanValue(path) ?? "");
	const items = options.map((option) => `<option value="${escapeHtml(option.value)}" ${String(option.value) === value ? "selected" : ""}>${escapeHtml(option.label)}</option>`).join("");
	return planFieldHtml({ path, label, control: `<select class="form-select" ${planInputAttributes(path, type, help)} ${isStructural ? "data-plan-redraw" : ""}>${items}</select>`, help });
}

function planSwitchHtml({ path, label, help = "", isStructural = false, isWide = false }) {
	const id = getPlanFieldId(path);
	return `
		<div class="mt-switch form-switch p-0 ${isWide ? "mt-form-wide" : ""}">
			<input type="checkbox" class="form-check-input" role="switch" id="${id}" data-plan-path="${path}" data-plan-type="boolean" ${help === "" ? "" : `aria-describedby="${id}Help"`} ${getPlanValue(path) ? "checked" : ""} ${isStructural ? "data-plan-redraw" : ""}>
			<div>
				<label for="${id}">${escapeHtml(label)}</label>
				${help === "" ? "" : `<div class="form-text" id="${id}Help">${escapeHtml(help)}</div>`}
			</div>
		</div>`;
}

function planDetailsHtml(key, title, contentHtml) {
	return `<details class="mt-more mt-form-wide" data-details="${key}"><summary>${escapeHtml(title)}</summary><div class="mt-form-grid mt-3">${contentHtml}</div></details>`;
}

function planCardHtml(title, contentHtml, { note = "", endHtml = "" } = {}) {
	return `
		<section class="mt-card">
			<div class="mt-card-head">
				<div class="min-w-0"><h2 class="mt-card-title mt-break">${escapeHtml(title)}</h2>${note === "" ? "" : `<p class="mt-card-note">${escapeHtml(note)}</p>`}</div>
				${endHtml === "" ? "" : `<div class="mt-card-end">${endHtml}</div>`}
			</div>
			<div class="mt-card-body">${contentHtml}</div>
		</section>`;
}

function planButtonHtml(action, label, { index = null, tone = "secondary", isDisabled = false } = {}) {
	const position = index === null ? "" : `data-index="${index}"`;
	return `<button type="button" class="btn btn-${tone} btn-sm" data-plan-action="${action}" ${position} data-key="${action}-${index ?? ""}" ${isDisabled ? "disabled" : ""}>${escapeHtml(label)}</button>`;
}

function planCountriesHtml(path) {
	const selected = getPlanValue(path);
	const id = getPlanFieldId(path);
	const chips = selected
		.map((code) => `<button type="button" class="btn btn-secondary btn-sm" data-remove-country="${escapeHtml(code)}" data-country-path="${path}" data-key="${path}-${escapeHtml(code)}" aria-label="Remove ${escapeHtml(CountriesList[code]?.Country ?? code)}">${escapeHtml(CountriesList[code]?.Country ?? code)} <span aria-hidden="true">x</span></button>`)
		.join("");
	const options = Object.keys(CountriesList)
		.filter((code) => !selected.includes(code))
		.map((code) => ({ code, name: CountriesList[code].Country }))
		.sort((first, second) => first.name.localeCompare(second.name))
		.map((country) => `<option value="${country.code}">${escapeHtml(country.name)}</option>`)
		.join("");
	const control = `<select class="form-select" id="${id}" data-add-country="${path}" aria-describedby="${id}Error"><option value="">Add a country</option>${options}</select><div class="mt-chips">${chips}</div>`;
	return planFieldHtml({ path, label: "Countries", control, isWide: true });
}

function planDestinationsHtml(path) {
	const item = getPlanValue(path);
	return `${planSelectHtml({ path: `${path}.destinations`, label: "Works for", options: PlanDestinationOptions, isStructural: true })}${item.destinations === "Countries" ? planCountriesHtml(`${path}.countries`) : ""}`;
}

function planRoundingHtml(path) {
	const value = getPlanValue(path);
	const id = getPlanFieldId(path);
	const isCustom = value !== 60 && value !== 1;
	const options = [
		[60, "Every started minute counts"],
		[1, "By the second"],
		["custom", "Other"],
	];
	const select = `<select class="form-select" id="${id}Mode" data-rounding="${path}" data-key="${path}-mode">${options.map(([key, label]) => `<option value="${key}" ${key === (isCustom ? "custom" : value) ? "selected" : ""}>${label}</option>`).join("")}</select>`;
	return `
		<div><label class="form-label" for="${id}Mode">Call length</label>${select}</div>
		${isCustom ? planNumberHtml({ path, label: "Round up to this many seconds", min: 1 }) : ""}`;
}

// Step: What is included
function planCycleHtml() {
	const { type } = PlanDraft.cycle;
	const fields = [
		planSelectHtml({
			path: "cycle.type",
			label: "Starts again",
			isStructural: true,
			options: [
				{ value: "Days", label: "After a number of days" },
				{ value: "Monthly", label: "Every month" },
				{ value: "None", label: "Never" },
			],
		}),
	];
	if (type === "Days") fields.push(planNumberHtml({ path: "cycle.days", label: "Days", min: 1 }));
	if (type === "Monthly") fields.push(planNumberHtml({ path: "cycle.monthDay", label: "Day of the month", min: 1, help: "Short months use their last day." }));
	if (type === "Days") fields.push(planTextHtml({ path: "cycle.startDate", label: "First day of the current cycle", inputType: "date" }));
	if (type !== "None") fields.push(planSwitchHtml({ path: "cycle.renewsAutomatically", label: "Renews by itself", help: "When this is off, the plan ends at the end of the cycle.", isWide: true }));
	return fields.join("");
}

function planBundleHtml(bundle, index) {
	const path = `bundles.${index}`;
	const isData = bundle.kind === "Data";
	const amountLabel = bundle.kind === "Minutes" ? "Minutes" : bundle.kind === "Sms" ? "Messages" : "Amount";
	const fields = [planTextHtml({ path: `${path}.name`, label: "Name" })];
	if (!bundle.isUnlimited) {
		fields.push(planNumberHtml({ path: `${path}.amount`, label: amountLabel, step: "any", help: "Leave it empty if you do not know. Then nothing is limited until a balance check fills it in." }));
		if (isData) {
			fields.push(
				planSelectHtml({
					path: `${path}.unit`,
					label: "Unit",
					options: [
						{ value: "MB", label: "MB" },
						{ value: "GB", label: "GB" },
					],
				}),
			);
		}
	}
	if (!isData) fields.push(planDestinationsHtml(path));
	fields.push(planSwitchHtml({ path: `${path}.isUnlimited`, label: "Unlimited", isStructural: true, isWide: true }));
	if (isData) fields.push(planSwitchHtml({ path: `${path}.isLimitedToApps`, label: "Only for selected apps", help: "For example social data. ModemTel shows this balance, but the data proxy does not use it.", isWide: true }));

	const more = [];
	if (bundle.kind === "Minutes") {
		more.push(planRoundingHtml(`${path}.roundingSeconds`));
		more.push(planSwitchHtml({ path: `${path}.countIncoming`, label: "Incoming calls also use these minutes", isWide: true }));
	}
	more.push(planTextHtml({ path: `${path}.expiresAt`, label: "One-time bundle that ends on", type: "datetime", inputType: "datetime-local", help: "Leave it empty for a bundle that is filled again in every cycle." }));
	more.push(planSwitchHtml({ path: `${path}.rollsOver`, label: "Keep what is left for one more cycle", isWide: true }));
	fields.push(planDetailsHtml(`bundle-${bundle.id}`, "Advanced", more.join("")));

	const buttons = `${index === 0 ? "" : planButtonHtml("raise-bundle", "Use earlier", { index })}${planButtonHtml("remove-bundle", "Remove", { index, tone: "danger" })}`;
	return `<li class="mt-part"><div class="mt-part-head"><strong>${PlanKindLabels[bundle.kind]}</strong><div class="mt-card-end">${buttons}</div></div><div class="mt-form-grid">${fields.join("")}</div></li>`;
}

function getPlanMissingServices() {
	if (!PlanDraft.isEnabled || PlanDraft.bundles.length === 0) return [];
	const kinds = { calls: "Minutes", sms: "Sms", data: "Data" };
	return Object.keys(kinds).filter((service) => {
		const canPay = PlanDraft.payAsYouGo[service] ?? PlanDraft.payAsYouGo.mode !== "Off";
		return !canPay && !PlanDraft.bundles.some((bundle) => bundle.kind === kinds[service]);
	});
}

function planMissingHtml(advice) {
	const names = getPlanMissingServices().map((service) => PlanServiceLabels[service].toLowerCase());
	if (names.length === 0) return "";
	return noticeHtml("warning", "warning", `<strong>This plan has no ${names.join(" and no ")}, so ModemTel will refuse ${names.length === 1 ? "them" : "both"}.</strong> ${advice}`);
}

function planIncludedStepHtml() {
	const isFull = PlanDraft.bundles.length >= MaxPlanBundles;
	const add = [
		planButtonHtml("add-Minutes", "Add minutes", { isDisabled: isFull }),
		planButtonHtml("add-Data", "Add data", { isDisabled: isFull }),
		planButtonHtml("add-Sms", "Add messages", { isDisabled: isFull }),
	].join("");
	const advanced = [
		planTextHtml({ path: "cycle.startTime", label: "Time of day the cycle starts", inputType: "time" }),
		planTextHtml({ path: "timeZone", label: "Time zone", placeholder: "Asia/Muscat", help: "Leave it empty to use the server's time zone." }),
		planSelectHtml({
			path: "dataUnitBase",
			label: "1 GB is",
			type: "number",
			options: [
				{ value: 1024, label: "1024 MB" },
				{ value: 1000, label: "1000 MB" },
			],
		}),
	].join("");
	return [
		planCardHtml(
			"Plan",
			`<div class="mt-form-grid">
				${planTextHtml({ path: "name", label: "Name of the plan" })}
				${planNumberHtml({ path: "price", label: "Price", step: "any" })}
				${planTextHtml({ path: "currency", label: "Currency", placeholder: "OMR" })}
				${planCycleHtml()}
				${planDetailsHtml("plan-advanced", "Advanced", advanced)}
			</div>`,
		),
		planCardHtml(
			"Bundles",
			PlanDraft.bundles.length === 0
				? '<p class="mt-soft mb-0">Add what the plan includes, for example 120 minutes or 6 GB.</p>'
				: `<ol class="mt-parts">${PlanDraft.bundles.map(planBundleHtml).join("")}</ol>`,
			{ note: PlanDraft.bundles.length > 1 ? "Used from first to last." : "", endHtml: add },
		),
		planMissingHtml("Add a bundle, or allow paying from the credit in the next step."),
	].join("");
}

// Step: When it runs out
function planRateHtml(rate, index) {
	const path = `rates.${index}`;
	const priceLabels = { Calls: "Price per minute", Sms: "Price per message", Data: "Price per MB" };
	return `
		<li class="mt-part">
			<div class="mt-part-head"><strong>Price ${index + 1}</strong><div class="mt-card-end">${planButtonHtml("remove-rate", "Remove", { index, tone: "danger" })}</div></div>
			<div class="mt-form-grid">
				${planSelectHtml({
					path: `${path}.service`,
					label: "For",
					isStructural: true,
					options: [
						{ value: "Calls", label: "Calls" },
						{ value: "Sms", label: "Messages" },
						{ value: "Data", label: "Data" },
					],
				})}
				${planNumberHtml({ path: `${path}.price`, label: `${priceLabels[rate.service]}${PlanDraft.currency ? `, ${PlanDraft.currency}` : ""}`, step: "any" })}
				${rate.service === "Data" ? "" : planDestinationsHtml(path)}
				${rate.service === "Calls" ? planRoundingHtml(`${path}.roundingSeconds`) : ""}
			</div>
		</li>`;
}

function usesPayAsYouGo() {
	const { mode, calls, sms, data } = PlanDraft.payAsYouGo;
	return mode !== "Off" || [calls, sms, data].includes(true);
}

function planOverrideHtml(service) {
	return planSelectHtml({
		path: `payAsYouGo.${service}`,
		label: PlanServiceLabels[service],
		type: "override",
		isStructural: true,
		options: [
			{ value: "", label: "Same as above" },
			{ value: "true", label: "Continue and pay" },
			{ value: "false", label: "Stop" },
		],
	});
}

function planLimitsStepHtml() {
	const advanced = [
		planOverrideHtml("calls"),
		planOverrideHtml("sms"),
		planOverrideHtml("data"),
		planNumberHtml({ path: "dataMargin.percent", label: "Stop data early, percent", step: "any" }),
		planNumberHtml({ path: "dataMargin.megabytes", label: "Stop data early, MB", step: "any", help: "The smaller of the two is used." }),
	].join("");
	const cards = [
		planCardHtml(
			"When a bundle is used up",
			`<div class="mt-form-grid">
				${planSelectHtml({
					path: "payAsYouGo.mode",
					label: "Then",
					isStructural: true,
					help: "Stop refuses new calls and messages, and ends a call before the next unpaid minute. Emergency numbers always work.",
					options: [
						{ value: "Off", label: "Stop, so that nothing extra is paid" },
						{ value: "Fallback", label: "Continue and pay from the credit" },
						{ value: "Main", label: "There are no bundles, always pay from the credit" },
					],
				})}
				${planSwitchHtml({ path: "isEnabled", label: "Stop calls and messages when the plan says so", help: "When this is off, ModemTel only counts and warns. It never stops anything.", isStructural: true, isWide: true })}
				${planDetailsHtml("limits-advanced", "Advanced", advanced)}
			</div>`,
		),
	];
	cards.push(planMissingHtml("To allow it, choose to continue and pay, or add a bundle in the first step."));
	if (usesPayAsYouGo()) {
		cards.push(
			planCardHtml("Prices", PlanDraft.rates.length === 0 ? '<p class="mt-soft mb-0">Without prices, ModemTel cannot count the credit that is used.</p>' : `<ol class="mt-parts">${PlanDraft.rates.map(planRateHtml).join("")}</ol>`, {
				note: PlanDraft.rates.length > 1 ? "The first price that fits is used." : "",
				endHtml: planButtonHtml("add-rate", "Add a price"),
			}),
		);
	}
	const canEmail = SettingsData === null || SettingsData.isEmailAvailable;
	cards.push(
		planCardHtml(
			"Warnings",
			`<div class="mt-form-grid">
				${planTextHtml({ path: "warningLevels", label: "Warn at these percentages", type: "numbers", placeholder: "80, 95", help: "You are always told when something is used up." })}
				${planNumberHtml({ path: "expiryWarningDays", label: "Warn this many days before the end" })}
				${planTextHtml({ path: "webhookUrl", label: "Webhook for warnings", type: "optional", inputType: "url", placeholder: "https://", isWide: true, help: "Leave this and the addresses empty to use the ones in Settings." })}
				${planTextHtml({ path: "notifyEmails", label: "Email addresses for warnings", type: "list", placeholder: "name@example.com", isWide: true, attributes: canEmail ? "" : "disabled", help: canEmail ? "Separate addresses with commas." : "Email is off until the server has SMTP settings." })}
			</div>`,
		),
	);
	return cards.join("");
}

// Validation
function isWholeNumber(value, minimum, maximum) {
	return Number.isInteger(value) && value >= minimum && value <= maximum;
}

function isPlanQuantity(value, maximum = 1000000) {
	return typeof value === "number" && Number.isFinite(value) && value >= 0 && value <= maximum;
}

function isPlanName(value) {
	return value.trim() !== "" && value.trim().length <= 100;
}

function getPlanIncludedProblem() {
	const { cycle } = PlanDraft;
	if (!isPlanName(PlanDraft.name)) return ["name", "Enter a name of up to 100 characters."];
	if (!isPlanQuantity(PlanDraft.price)) return ["price", "Enter a price from 0 to 1,000,000."];
	if (!/^([a-z]{3})?$/i.test(PlanDraft.currency.trim())) return ["currency", "Use three letters, for example OMR."];
	if (cycle.type === "Days" && !isWholeNumber(cycle.days, 1, 3650)) return ["cycle.days", "Enter a whole number of days."];
	if (cycle.type === "Days" && !cycle.startDate) return ["cycle.startDate", "Choose the first day."];
	if (cycle.type === "Monthly" && !isWholeNumber(cycle.monthDay, 1, 31)) return ["cycle.monthDay", "Enter a day from 1 to 31."];
	for (const [index, bundle] of PlanDraft.bundles.entries()) {
		const path = `bundles.${index}`;
		if (!isPlanName(bundle.name)) return [`${path}.name`, "Enter a name of up to 100 characters."];
		if (bundle.amount !== null && !isPlanQuantity(bundle.amount)) return [`${path}.amount`, "Enter a number from 0 to 1,000,000, or leave it empty."];
		if (bundle.kind !== "Data" && bundle.destinations === "Countries" && bundle.countries.length === 0) return [`${path}.countries`, "Add at least one country."];
		if (bundle.kind === "Minutes" && !isWholeNumber(bundle.roundingSeconds, 1, 3600)) return [`${path}.roundingSeconds`, "Enter a whole number of seconds from 1."];
	}
	return null;
}

function getPlanLimitsProblem() {
	if (PlanDraft.payAsYouGo.mode === "Main" && PlanDraft.bundles.length > 0) return ["payAsYouGo.mode", "This plan has bundles. Remove them first, or choose another answer."];
	if (!isPlanQuantity(PlanDraft.dataMargin.percent, 50)) return ["dataMargin.percent", "Enter a number from 0 to 50."];
	if (!isPlanQuantity(PlanDraft.dataMargin.megabytes)) return ["dataMargin.megabytes", "Enter a number from 0."];
	for (const [index, rate] of (usesPayAsYouGo() ? PlanDraft.rates : []).entries()) {
		if (!isPlanQuantity(rate.price)) return [`rates.${index}.price`, "Enter a price from 0."];
		if (rate.service !== "Data" && rate.destinations === "Countries" && rate.countries.length === 0) return [`rates.${index}.countries`, "Add at least one country."];
		if (rate.service === "Calls" && !isWholeNumber(rate.roundingSeconds, 1, 3600)) return [`rates.${index}.roundingSeconds`, "Enter a whole number of seconds from 1."];
	}
	if (!PlanDraft.warningLevels.every((level) => isWholeNumber(level, 1, 99))) return ["warningLevels", "Use whole numbers from 1 to 99, separated by commas."];
	if (PlanDraft.warningLevels.length > 10) return ["warningLevels", "Use at most 10."];
	if (!isWholeNumber(PlanDraft.expiryWarningDays, 0, 60)) return ["expiryWarningDays", "Enter a whole number of days from 0 to 60."];
	if (PlanDraft.webhookUrl && !isWebUrl(PlanDraft.webhookUrl)) return ["webhookUrl", "Enter a full URL that starts with http:// or https://."];
	if (!PlanDraft.notifyEmails.every(isEmailAddress)) return ["notifyEmails", "Check the email addresses."];
	if (PlanDraft.notifyEmails.length > MaxNotifyEmails) return ["notifyEmails", `Use at most ${MaxNotifyEmails}.`];
	return null;
}

function findPlanProblem() {
	const checks = { included: getPlanIncludedProblem, limits: getPlanLimitsProblem, check: getPlanCheckProblem };
	for (const step of PlanSteps) {
		const problem = checks[step]();
		if (problem !== null) return { step: step, path: problem[0], message: problem[1] };
	}
	return null;
}

function showPlanProblem(problem) {
	if (problem.step !== CurrentPlanStep) goToRoute("plans", CurrentPlanNumberId, "setup", problem.step);
	setPlanStep(problem.step);
	renderPlanStep();
	const input = $(`#${getPlanFieldId(problem.path)}`);
	input.closest("details").prop("open", true);
	setFieldError(input, problem.message);
	input.trigger("focus");
}

// Start
function planTemplateHtml(template, index) {
	const source = template.source && isWebUrl(template.source) ? ` <a href="${escapeHtml(template.source)}" target="_blank" rel="noopener noreferrer">Operator's page</a>` : "";
	const checked = template.checkedOn ? ` Checked ${escapeHtml(new Date(template.checkedOn).toLocaleDateString())}.` : "";
	return `
		<li>
			<div class="mt-list-main">
				<strong>${escapeHtml(template.name)}</strong>
				<span class="mt-soft mt-small">${escapeHtml(template.description)}</span>
				${template.isExample ? `<div class="mt-small mt-1">${badgeHtml("Example", "warning")} It can be out of date, so check every value.${checked}${source}</div>` : ""}
			</div>
			<button type="button" class="btn btn-secondary btn-sm" data-use-template="${index}" data-key="template-${index}">Use this</button>
		</li>`;
}

function renderPlanStart() {
	const templates = PlanTemplatesList === null ? (planTemplatesError === null ? skeletonHtml(4) : errorStateHtml("Ready-made plans could not be loaded", planTemplatesError)) : `<ul class="mt-list">${PlanTemplatesList.map(planTemplateHtml).join("")}</ul>`;
	setHtml(
		planStart,
		`<section class="mt-card">
			<div class="mt-card-head">
				<div><h2 class="mt-card-title">Choose how to start</h2><p class="mt-card-note">You can change everything afterwards.</p></div>
				<div class="mt-card-end"><button type="button" class="btn btn-primary btn-sm" data-start-empty data-key="empty">Start empty</button></div>
			</div>
			${templates}
		</section>`,
	);
}

async function loadPlanTemplates() {
	planTemplatesError = null;
	renderPlanStart();
	try {
		PlanTemplatesList = await FetchPlanTemplatesFromAPI();
	} catch (error) {
		planTemplatesError = error;
	}
	renderPlanStart();
}

function choosePlanStart(plan) {
	startPlanDraft(plan, true);
	renderPlansPage();
	planStepBody.find("input").first().trigger("focus");
}

// Form
function setPlanStep(step) {
	CurrentPlanStep = PlanSteps.includes(step) ? step : "included";
}

function renderPlanStep() {
	const openDetails = planStepBody
		.find("details[open]")
		.toArray()
		.map((element) => element.dataset.details);
	const focused = planStepBody[0].contains(document.activeElement) ? document.activeElement : null;
	const focusedId = focused?.id;
	const focusedKey = focused?.dataset.key;
	const renderers = { included: planIncludedStepHtml, limits: planLimitsStepHtml, check: planCheckStepHtml };

	planStepBody.html(renderers[CurrentPlanStep]());
	renderedPlanStep = CurrentPlanStep;
	planStepBody.find("details").each((index, element) => {
		element.open = openDetails.includes(element.dataset.details);
	});
	if (CurrentPlanStep === "check") renderPlanTest();
	if (focusedId) $(`#${focusedId}`).trigger("focus");
	else if (focusedKey) planStepBody.find(`[data-key="${CSS.escape(focusedKey)}"]`).trigger("focus");

	planStepLinks.each((index, element) => {
		const isActive = element.dataset.planStep === CurrentPlanStep;
		$(element)
			.attr("href", getRouteHash({ name: "plans", params: [CurrentPlanNumberId, "setup", element.dataset.planStep] }))
			.toggleClass("active", isActive)
			.attr("aria-current", isActive ? "step" : null);
	});
	const nextStep = PlanSteps[PlanSteps.indexOf(CurrentPlanStep) + 1];
	nextPlanStepLink.prop("hidden", !nextStep).attr("href", nextStep ? getRouteHash({ name: "plans", params: [CurrentPlanNumberId, "setup", nextStep] }) : null);
	deletePlanButton.prop("hidden", SavedPlanData === null).toggleClass("me-auto", SavedPlanData !== null);
	updatePlanSaveButton();
}

function fillPlanSetup(item) {
	if (item.plan !== null && !IsSavingPlan) {
		const isChangedElsewhere = SavedPlanData !== null && PlanChanges.compare(SavedPlanData, item.plan).hasChanges;
		if (PlanDraft === null || (isChangedElsewhere && !hasUnsavedPlanChanges())) startPlanDraft(item.plan, false);
	}
	planStart.prop("hidden", PlanDraft !== null);
	planForm.prop("hidden", PlanDraft === null);
	if (renderedPlanStep === null) loadPlanSetupSettings();
	if (PlanDraft === null) {
		if (PlanTemplatesList === null && planTemplatesError === null) loadPlanTemplates();
		return;
	}
	if (renderedPlanStep !== CurrentPlanStep) renderPlanStep();
}

async function loadPlanSetupSettings() {
	if (SettingsData !== null) return;
	await loadSettings();
	if (SettingsData !== null && PlanDraft !== null && CurrentPlanStep === "limits" && !planStepBody[0].contains(document.activeElement)) renderPlanStep();
}

function getPlanToSave() {
	const plan = ChangesHelper.snapshot(PlanDraft);
	plan.name = plan.name.trim();
	plan.currency = plan.currency.trim().toUpperCase();
	plan.timeZone = plan.timeZone?.trim() || null;
	plan.webhookUrl = plan.webhookUrl?.trim() || null;
	for (const bundle of plan.bundles) if (bundle.isUnlimited) bundle.amount = null;
	if (!usesPayAsYouGo()) plan.rates = plan.rates.filter((rate) => isPlanQuantity(rate.price));
	plan.cycle.days ??= NewPlanData.cycle.days;
	plan.cycle.monthDay ??= NewPlanData.cycle.monthDay;
	plan.syncMethods = plan.syncMethods.map(getPlanMethodToSend);
	return plan;
}

async function savePlan() {
	if (IsSavingPlan || PlanDraft === null) return;
	const problem = findPlanProblem();
	if (problem !== null) {
		showPlanProblem(problem);
		return;
	}

	const id = CurrentPlanNumberId;
	const isNew = SavedPlanData === null;
	IsSavingPlan = true;
	planFields.prop("disabled", true);
	setButtonBusy(savePlanButton, true);
	try {
		const item = await SavePlanToAPI(id, getPlanToSave());
		IsSavingPlan = false;
		if (id === CurrentPlanNumberId) startPlanDraft(item.plan, false);
		setPlanItem(item);
		showSuccess("Plan saved.");
		if (isNew && id === CurrentPlanNumberId) goToRoute("plans", id);
	} catch (error) {
		showError("The plan could not be saved.", error);
	} finally {
		IsSavingPlan = false;
		planFields.prop("disabled", false);
		setButtonBusy(savePlanButton, false);
		updatePlanSaveButton();
	}
}

async function deletePlan() {
	const id = CurrentPlanNumberId;
	const isConfirmed = await new BootstrapConfirmDialog({
		title: "Delete this plan?",
		message: "ModemTel stops counting and limiting this number. The history stays.",
		confirmText: "Delete",
		confirmButtonClass: "btn-danger",
	}).show();
	if (!isConfirmed) return;

	setButtonBusy(deletePlanButton, true);
	try {
		await DeletePlanToAPI(id);
		clearPlanSetup();
		setPlanItem({ ...findPlanItem(id), plan: null, state: null });
		showSuccess("Plan deleted.");
		if (id === CurrentPlanNumberId) goToRoute("plans");
	} catch (error) {
		showError("The plan could not be deleted.", error);
	} finally {
		setButtonBusy(deletePlanButton, false);
	}
}

function readPlanInput(input) {
	const value = input.value;
	const readers = {
		boolean: () => input.checked,
		number: () => (value === "" && !input.validity?.badInput ? null : Number(input.valueAsNumber ?? value)),
		list: () => splitListInput($(input)),
		numbers: () => splitListInput($(input)).map((part) => Number(part.replace("%", ""))),
		datetime: () => (value === "" ? null : new Date(value).toISOString()),
		override: () => (value === "" ? null : value === "true"),
		optional: () => (value === "" ? null : value),
	};
	return (readers[input.dataset.planType] ?? (() => value))();
}

function handlePlanInput(event) {
	const input = event.target;
	if (!input.dataset.planPath) return;
	const type = input.dataset.planType;
	setPlanValue(input.dataset.planPath, type === "number" && input.tagName === "SELECT" ? Number(input.value) : readPlanInput(input));
	if (input.classList.contains("is-invalid")) setFieldError($(input), null);
	if (event.type === "change" && "planRedraw" in input.dataset) renderPlanStep();
	updatePlanSaveButton();
}

const PlanActions = {
	"add-Minutes": () => addPlanBundle("Minutes"),
	"add-Data": () => addPlanBundle("Data"),
	"add-Sms": () => addPlanBundle("Sms"),
	"remove-bundle": (index) => removePlanBundle(index),
	"raise-bundle": (index) => PlanDraft.bundles.splice(index - 1, 0, ...PlanDraft.bundles.splice(index, 1)),
	"add-rate": () => PlanDraft.rates.push({ service: "Calls", destinations: "Local", countries: [], price: null, roundingSeconds: 60 }),
	"remove-rate": (index) => PlanDraft.rates.splice(index, 1),
};

function addPlanBundle(kind) {
	PlanDraft.bundles.push({ id: createPlanPartId("bundle"), kind: kind, amount: null, isUnlimited: false, destinations: "Local", countries: [], countIncoming: false, rollsOver: false, isLimitedToApps: false, expiresAt: null, ...NewPlanBundles[kind] });
}

function removePlanBundle(index) {
	const [bundle] = PlanDraft.bundles.splice(index, 1);
	for (const method of PlanDraft.syncMethods) method.rules = method.rules.filter((rule) => rule.bundleId !== bundle.id);
}

function bindPlanFields() {
	planStepBody.on("input change", handlePlanInput);
	planStepBody.on("click", "[data-plan-action]", (event) => {
		const action = PlanActions[event.currentTarget.dataset.planAction];
		if (!action) return;
		action(Number(event.currentTarget.dataset.index));
		renderPlanStep();
	});
	planStepBody.on("change", "[data-rounding]", (event) => {
		setPlanValue(event.target.dataset.rounding, event.target.value === "custom" ? 30 : Number(event.target.value));
		renderPlanStep();
	});
	planStepBody.on("change", "[data-add-country]", (event) => {
		getPlanValue(event.target.dataset.addCountry).push(event.target.value);
		renderPlanStep();
	});
	planStepBody.on("click", "[data-remove-country]", (event) => {
		const { removeCountry, countryPath } = event.currentTarget.dataset;
		setPlanValue(
			countryPath,
			getPlanValue(countryPath).filter((code) => code !== removeCountry),
		);
		renderPlanStep();
	});
}

function bindPlanSetup() {
	planStart.on("click", "[data-start-empty]", () => choosePlanStart(NewPlanData));
	planStart.on("click", "[data-use-template]", (event) => choosePlanStart(PlanTemplatesList[Number(event.currentTarget.dataset.useTemplate)].plan));
	planStart.on("click", '[data-action="retry"]', loadPlanTemplates);
	deletePlanButton.on("click", deletePlan);
	planForm.on("submit", (event) => {
		event.preventDefault();
		savePlan();
	});
}

/** Init **/

function initPlanSetupTab() {
	bindPlanFields();
	bindPlanSetup();
}
