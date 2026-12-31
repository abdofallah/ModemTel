/** Constants **/

const PlanStatusLabels = {
	Fine: { label: "Fine", tone: "success" },
	Low: { label: "Running low", tone: "warning" },
	Stopped: { label: "Stopped", tone: "danger" },
	NotLimited: { label: "Nothing is limited", tone: "" },
	NotIncluded: { label: "Not in the plan", tone: "" },
	Off: { label: "Counting only", tone: "" },
};

const PlanCodeTexts = {
	PLAN_MINUTES_EXHAUSTED: "The minutes of the plan are used up.",
	PLAN_SMS_EXHAUSTED: "The messages of the plan are used up.",
	PLAN_DATA_EXHAUSTED: "The data of the plan is used up.",
	PLAN_EXPIRED: "The plan has ended.",
	CREDIT_EXHAUSTED: "The credit on the SIM card is used up.",
	DESTINATION_NOT_COVERED: "The plan does not cover this destination.",
};

const PlanRunCodeTexts = {
	NO_REPLY: "The network did not reply. Some SIM cards answer only on 2G.",
	MENU_CHANGED: "The menu is not the same as before, so nothing more was sent.",
	MENU_ENDED: "The menu ended before the last answer.",
	NOT_MATCHED: "The reply arrived, but not every value was found in it.",
	CONFLICT: "Two rules found different values for the same thing.",
	SEND_FAILED: "The request could not be sent.",
	IN_CALL: "The modem is in a call.",
	INTERRUPTED: "A call or a message needed the modem, so the check stopped.",
	NO_2G: "There is no 2G network here for this SIM card.",
	NETWORK_SWITCH_FAILED: "The modem could not switch its network.",
	TIMEOUT: "The check took too long.",
	PLAN_CHANGED: "The plan changed during the check.",
	TEXT_TOO_LONG: "The text is too long for one message, so nothing was sent.",
};

const PlanKindLabels = { Minutes: "Minutes", Data: "Data", Sms: "Messages" };
const PlanServiceLabels = { calls: "Calls", sms: "Messages", data: "Data" };
const PlanLocalUseLabels = {
	calls: {
		Credit: { label: "Local: pay as you go", tone: "warning" },
		Refused: { label: "Local calls refused", tone: "danger" },
		NotStopped: { label: "Local calls used up", tone: "warning" },
	},
	sms: {
		Credit: { label: "Local: pay as you go", tone: "warning" },
		Refused: { label: "Local messages refused", tone: "danger" },
		NotStopped: { label: "Local messages used up", tone: "warning" },
	},
};

/** Functions **/

function createPlanPartId(prefix) {
	return `${prefix}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`;
}

function formatDecimal(value, digits = 2) {
	return Number(value).toLocaleString(undefined, { maximumFractionDigits: digits });
}

function formatPlanSeconds(seconds) {
	const whole = Math.max(0, Math.round(seconds));
	const minutes = Math.floor(whole / 60);
	const rest = whole % 60;
	if (rest === 0) return `${formatCount(minutes)} min`;
	return minutes === 0 ? `${rest} s` : `${formatCount(minutes)} min ${rest} s`;
}

function formatPlanBytes(bytes, base = 1024) {
	const megabytes = bytes / base ** 2;
	if (Math.abs(megabytes) >= base) return `${formatDecimal(megabytes / base)} GB`;
	return `${formatDecimal(megabytes, Math.abs(megabytes) < 10 ? 2 : 0)} MB`;
}

function isPlanCheckRunningOnModem(imei) {
	return PlansList?.some((item) => item.modemIMEI === imei && item.state?.sync.isRunning) ?? false;
}

function formatPlanAmount(amount, unit, base = 1024) {
	if (amount === null || amount === undefined) return "Not known";
	if (unit === "seconds") return formatPlanSeconds(amount);
	if (unit === "bytes") return formatPlanBytes(amount, base);
	return pluralize(amount, "message");
}

function formatMoney(amount, currency) {
	return `${formatDecimal(amount, 3)} ${currency ?? ""}`.trim();
}

function getBundleTone(bundle, plan) {
	if (bundle.isExpired || bundle.remaining === 0) return "is-danger";
	return bundle.usedPercent !== null && bundle.usedPercent >= Math.min(...plan.warningLevels, 100) ? "is-warning" : "";
}

function getBundleLeftText(bundle, plan) {
	if (bundle.isExpired) return "Ended";
	if (bundle.isUnlimited) return "Unlimited";
	if (bundle.remaining === null) return "Amount not known";
	const left = formatPlanAmount(bundle.remaining, bundle.unit, plan.dataUnitBase);
	return bundle.amount === null ? `${left} left` : `${left} left of ${formatPlanAmount(bundle.amount + bundle.rolledOver, bundle.unit, plan.dataUnitBase)}`;
}

function bundleMeterHtml(bundle, plan) {
	const hasMeter = !bundle.isUnlimited && bundle.usedPercent !== null;
	const left = Math.min(100, Math.max(0, 100 - (bundle.usedPercent ?? 0)));
	return `
		<div class="mt-bundle">
			<div class="mt-meter-row mb-0"><span class="mt-break">${escapeHtml(bundle.name)}</span><strong class="mt-num">${escapeHtml(getBundleLeftText(bundle, plan))}</strong></div>
			${hasMeter ? `<div class="mt-meter ${getBundleTone(bundle, plan)}" role="progressbar" aria-label="${escapeHtml(bundle.name)}, left" aria-valuemin="0" aria-valuemax="100" aria-valuenow="${Math.round(left)}"><span style="width: ${left}%"></span></div>` : ""}
		</div>`;
}

function isPayingAfterBundles(service) {
	return service.status === "Low" && service.isPayAsYouGo;
}

function planStatusBadgeHtml(item) {
	if (!item?.state) return '<span class="mt-soft">No plan</span>';
	const { state } = item;
	if (state.status !== "Low") return statusBadgeHtml(PlanStatusLabels, state.status);
	const services = Object.keys(PlanServiceLabels);
	const findLocalUse = (use) => services.find((service) => state[service].localUsedUp === use);
	const refused = findLocalUse("Refused");
	if (refused) return statusBadgeHtml(PlanLocalUseLabels[refused], "Refused");
	if (services.some((service) => isPayingAfterBundles(state[service]))) return badgeHtml("Pay as you go", "warning");
	const paid = findLocalUse("Credit");
	return paid ? statusBadgeHtml(PlanLocalUseLabels[paid], "Credit") : statusBadgeHtml(PlanStatusLabels, state.status);
}

function getPlanRenewalText(plan, state) {
	if (state.isRenewalUnconfirmed) return "Renewal not confirmed";
	if (state.isExpired) return `Ended ${formatDateTime(state.cycleEnd)}`;
	if (state.cycleEnd === null) return "No end date";
	const days = state.daysLeft === 0 ? "today" : `in ${pluralize(state.daysLeft, "day")}`;
	return `${plan.cycle.renewsAutomatically ? "Renews" : "Ends"} ${days}`;
}

function getPlanSyncText(state) {
	if (state.sync.isRunning) return "Checking the balance now";
	if (state.sync.lastSuccessAt === null) return "Balance never checked with the operator";
	return `Balance checked ${formatListTime(state.sync.lastSuccessAt).replace(/^Today, /, "today at ")}`;
}

function getPlanRunMessage(run) {
	return toSentence(run.message || PlanRunCodeTexts[run.code] || "The balance check did not work");
}
