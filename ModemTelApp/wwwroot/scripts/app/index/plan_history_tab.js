/** Global Variables & State **/

let PlanHistory = null;

/** Constants **/

const PlanHistoryTypes = {
	Call: "Calls",
	Sms: "Messages",
	Data: "Data",
	SyncCorrection: "Balance checks",
	ManualCorrection: "Values you entered",
	CycleStart: "New cycles",
	PlanChange: "Plan changes",
};

const PlanHistoryTitles = {
	Call: "Call",
	Sms: "Message",
	Data: "Data",
	SyncCorrection: "Balance check",
	ManualCorrection: "Value entered by hand",
	CycleStart: "New cycle",
	PlanChange: "Plan changed",
};

const PlanUseTypes = ["Call", "Sms", "Data"];

/** Element Selectors **/

const planHistoryFilters = $("#planHistoryFilters");
const planHistoryTypeSelect = planHistoryFilters.find("#planHistoryTypeSelect");
const planHistoryFromInput = planHistoryFilters.find("#planHistoryFromInput");
const planHistoryToInput = planHistoryFilters.find("#planHistoryToInput");
const planHistoryList = $("#planHistoryList");
const planHistoryPager = $("#planHistoryPager");

/** Functions **/

function getPlanHistoryFilters() {
	const range = getHistoryDateRange(planHistoryFromInput, planHistoryToInput);
	return range === null ? null : { type: planHistoryTypeSelect.val(), ...range };
}

function getPlanHistoryUnit(bundleId, entry) {
	const bundle = findPlanItem(CurrentPlanNumberId)?.state?.bundles.find((current) => current.id === bundleId);
	return bundle?.unit ?? entry.unit;
}

function getPlanHistoryChangeHtml(entry) {
	const plan = findPlanItem(CurrentPlanNumberId)?.plan;
	const format = (value, bundleId) => escapeHtml(formatPlanAmount(value, getPlanHistoryUnit(bundleId, entry), plan?.dataUnitBase));
	const formatBalance = (balance) => {
		const isKnownUnit = Boolean(getPlanHistoryUnit(balance.bundleId, entry));
		return isKnownUnit ? `${format(balance.before, balance.bundleId)} to ${format(balance.after, balance.bundleId)}` : "changed, this bundle is no longer in the plan";
	};
	const lines = [
		...entry.charges.map((charge) => `${format(charge.amount, charge.bundleId)} from ${escapeHtml(charge.bundleName)}`),
		...entry.balances.map((balance) => `${escapeHtml(balance.bundleName)}: ${formatBalance(balance)}`),
	];
	const formatCredit = (value) => escapeHtml(value === null ? "not known" : formatMoney(value, plan?.currency));
	const creditChange = entry.creditAfter === null || entry.creditBefore === entry.creditAfter ? null : `${formatCredit(entry.creditBefore)} to ${formatCredit(entry.creditAfter)}`;
	if (entry.cost > 0) lines.push(`${escapeHtml(formatMoney(entry.cost, plan?.currency))} from the credit`);
	if (creditChange !== null) lines.push(`Credit: ${creditChange}`);
	if (lines.length === 0) return PlanUseTypes.includes(entry.type) ? '<span class="mt-soft">Nothing was counted</span>' : "-";
	return lines.map((line) => `<div class="mt-break">${line}</div>`).join("");
}

function createPlanHistoryRowHtml(entry) {
	const hasAmount = PlanUseTypes.includes(entry.type) && entry.amount !== null;
	const base = findPlanItem(CurrentPlanNumberId)?.plan?.dataUnitBase;
	const title = PlanHistoryTitles[entry.type] ?? entry.type;
	const note = entry.destination || entry.note || "";
	return `
		<tr>
			<td data-lead><div>
				<span class="mt-cell-main">${escapeHtml(title)}</span>
				<span class="mt-cell-sub">${escapeHtml(note === title ? "" : note)}</span>
			</div></td>
			<td data-label="Real use" class="mt-num">${hasAmount ? escapeHtml(formatPlanAmount(entry.amount, entry.unit, base)) : "-"}</td>
			<td data-label="Counted"><div>${getPlanHistoryChangeHtml(entry)}</div></td>
			<td data-label="Time" class="mt-cell-nowrap">${escapeHtml(formatListTime(entry.at))}</td>
		</tr>`;
}

function createPlanHistoryTableHtml(entries) {
	if (PlansList === null) return skeletonHtml(8);
	return `
		<table class="mt-table">
			<thead><tr><th scope="col">What</th><th scope="col">Real use</th><th scope="col">Counted</th><th scope="col">Time</th></tr></thead>
			<tbody>${entries.map(createPlanHistoryRowHtml).join("")}</tbody>
		</table>`;
}

function openPlanHistory() {
	planHistoryFilters[0].reset();
	PlanHistory.reset();
	PlanHistory.load();
}

function clearPlanHistoryFilters() {
	planHistoryFilters[0].reset();
	PlanHistory.load();
}

function createPlanHistory() {
	PlanHistory = new HistoryList({
		url: () => getPlanUrl(CurrentPlanNumberId, "/history"),
		container: planHistoryList,
		pager: planHistoryPager,
		errorTitle: "The history could not be loaded",
		emptyState: { icon: "sim", title: "Nothing counted yet", text: "Every call, message and balance check that changes this plan is listed here." },
		getFilters: getPlanHistoryFilters,
		renderTable: createPlanHistoryTableHtml,
	});
}

function refreshPlanHistory(event, item) {
	if (CurrentRoute?.name === "plans" && CurrentPlanView === "history" && item.phoneNumberId === CurrentPlanNumberId) PlanHistory.refresh();
}

function bindPlanHistory() {
	planHistoryFilters.on("change", () => PlanHistory.load());
	planHistoryFilters.on("submit", (event) => event.preventDefault());
	planHistoryList.on("click", '[data-action="retry"]', () => PlanHistory.retry());
	planHistoryList.on("click", '[data-action="clear-filters"]', clearPlanHistoryFilters);
	planHistoryPager.on("click", "[data-page]", (event) => PlanHistory.load(Number(event.currentTarget.dataset.page)));
	$(document).on("live:plan.updated", refreshPlanHistory);
	$(document).on("data:plans", () => PlanHistory.redraw());
}

/** Init **/

function initPlanHistoryTab() {
	createPlanHistory();
	fillSelect(planHistoryTypeSelect, [{ value: "", label: "Everything" }, ...Object.entries(PlanHistoryTypes).map(([value, label]) => ({ value, label }))]);
	bindPlanHistory();
}
