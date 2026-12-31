/** Global Variables & State **/

let CurrentPlanTest = null;
let IsStartingPlanTest = false;
let IsApplyingPlanTest = false;
let IsSuggestingPlanRule = false;

/** Constants **/

const MaxPlanMethods = 10;
const MaxPlanMenuSteps = 10;
const PlanRuleUnitOptions = [
	{ value: "", label: "The one in the reply" },
	{ value: "Minutes", label: "Minutes" },
	{ value: "MB", label: "MB" },
	{ value: "GB", label: "GB" },
	{ value: "Messages", label: "Messages" },
];
const PlanRuleMissingOptions = [
	{ value: "Error", label: "Show an error" },
	{ value: "Zero", label: "Count it as 0 left" },
];
const PlanRuleTargets = {
	BundleLeft: "left",
	BundleUsed: "used",
	Expiry: "end date",
	NothingActive: "nothing active, so 0 left",
};
const PlanRunStatusLabels = {
	Waiting: { label: "Not started", tone: "" },
	Running: { label: "Running", tone: "info" },
	Succeeded: { label: "Worked", tone: "success" },
	Partial: { label: "Partly worked", tone: "warning" },
	Failed: { label: "Did not work", tone: "danger" },
	Canceled: { label: "Stopped", tone: "" },
};

/** API Functions **/

function StartPlanTestToAPI(phoneNumberId, test) {
	return sendDashboardRequest("POST", getPlanUrl(phoneNumberId, "/test"), test);
}

function ApplyPlanRunToAPI(runId) {
	return sendDashboardRequest("POST", `/app/plan-runs/${encodeURIComponent(runId)}/apply`);
}

function SuggestPlanRuleToAPI(selection) {
	return sendDashboardRequest("POST", "/app/plan-rules/suggest", selection);
}

/** Functions **/

// Run
function planRunPageHtml(page) {
	return `
		<li>
			<pre class="mt-reply" dir="auto">${escapeHtml(page.text)}</pre>
			${page.answer === null ? "" : `<div class="mt-soft mt-small">Answered: <strong>${escapeHtml(page.answer)}</strong></div>`}
		</li>`;
}

function getPlanZeroText(rule) {
	return `${rule.value}, because the line is missing`;
}

function planRunMethodHtml(method, showsProblem) {
	const found = method.rules.filter((rule) => rule.isFound).map((rule) => rule.value);
	const zeros = method.rules.filter((rule) => rule.isZeroConcluded).map(getPlanZeroText);
	return `
		<div>
			<div class="mt-part-head"><strong class="mt-break">${escapeHtml(method.name)}</strong>${statusBadgeHtml(PlanRunStatusLabels, method.status)}</div>
			${method.pages.length === 0 ? "" : `<ol class="mt-replies">${method.pages.map(planRunPageHtml).join("")}</ol>`}
			${found.length === 0 ? "" : `<div class="mt-small">Found: <strong class="mt-num">${escapeHtml(found.join(", "))}</strong></div>`}
			${zeros.map((text) => `<div class="mt-small">Counted as <strong class="mt-num">${escapeHtml(text)}</strong></div>`).join("")}
			${showsProblem && method.message ? `<div class="mt-small mt-text-warning mt-break">${escapeHtml(toSentence(method.message))}</div>` : ""}
		</div>`;
}

function planRunHtml(run) {
	const notice =
		run.status === "Running"
			? `<div role="status"><span class="spinner-border spinner-border-sm" aria-hidden="true"></span> ${escapeHtml(run.step || "Running")}</div>`
			: run.status === "Failed"
				? noticeHtml("danger", "warning", `${escapeHtml(getPlanRunMessage(run))} Nothing was changed.${run.code === "NO_REPLY" ? planNetworkHintHtml() : ""}`)
				: run.status === "Partial"
					? noticeHtml("warning", "warning", `${escapeHtml(getPlanRunMessage(run))}${run.code === "NO_REPLY" ? planNetworkHintHtml() : ""}`)
					: run.status === "Canceled"
						? noticeHtml("info", "info", "The check was stopped. Nothing was changed.")
						: "";
	return `<div class="mt-stack">${notice}${run.methods.map((method) => planRunMethodHtml(method, run.methods.length > 1)).join("")}</div>`;
}

function planNetworkHintHtml() {
	const modem = findModem(findPlanItem(CurrentPlanNumberId)?.modemIMEI);
	if (modem === null || modem.is2GSwitchEnabled) return "";
	return ` <a href="${escapeHtml(getRouteHash({ name: "modems", params: [modem.imei, "configuration"] }))}">Allow 2G for balance checks</a>`;
}

// Methods
function getPlanBundleName(bundleId) {
	return PlanDraft.bundles.find((bundle) => bundle.id === bundleId)?.name ?? "Removed bundle";
}

function getPlanRuleTitle(rule) {
	if (rule.target === "Credit") return "Credit on the SIM card";
	if (rule.bundleId === null) return rule.target === "Expiry" ? "End date of the plan" : "Nothing active, so every bundle is 0";
	return `${getPlanBundleName(rule.bundleId)}: ${PlanRuleTargets[rule.target]}`;
}

function planUssdHtml(method, path) {
	const { steps, nextPage } = method.ussd;
	const items = steps.map(
		(step, index) => `
			<li><span class="mt-break">Answer <strong>${escapeHtml(step.answer)}</strong>, only if it is still "<bdi>${escapeHtml(step.expect)}</bdi>"</span></li>`,
	);
	if (nextPage !== null) items.push(`<li><span class="mt-break">While the page offers "<bdi>${escapeHtml(nextPage.expect)}</bdi>", answer <strong>${escapeHtml(nextPage.answer)}</strong>, up to ${nextPage.maxPages} times</span></li>`);
	const canUndo = steps.length > 0 || nextPage !== null;
	return `
		${planTextHtml({ path: `${path}.ussd.code`, label: "Code to dial", placeholder: "*100#" })}
		${nextPage === null ? "" : planNumberHtml({ path: `${path}.ussd.nextPage.maxPages`, label: "Read at most this many next pages", min: 1 })}
		<div class="mt-form-wide">
			<div class="mt-part-head"><span class="form-label mb-0">Menu answers</span>${canUndo ? planButtonHtml("undo-step", "Remove the last one", { index: PlanDraft.syncMethods.indexOf(method) }) : ""}</div>
			${items.length === 0 ? '<p class="mt-soft mt-small mb-0">None. If the reply is a menu, run a test and choose from it.</p>' : `<ol class="mt-answers">${items.join("")}</ol>`}
		</div>`;
}

function planSmsHtml(path) {
	return `
		${planTextHtml({ path: `${path}.sms.number`, label: "Send to", inputType: "tel" })}
		${planTextHtml({ path: `${path}.sms.text`, label: "Text" })}
		${planTextHtml({ path: `${path}.sms.sender`, label: "Reply comes from", help: "Leave it empty if the reply comes from the number above." })}
		${planNumberHtml({ path: `${path}.sms.waitSeconds`, label: "Wait this many seconds", min: 10 })}`;
}

function planRuleHtml(rule, methodIndex, ruleIndex) {
	const path = `syncMethods.${methodIndex}.rules.${ruleIndex}`;
	const canCountAsZero = rule.target === "BundleLeft" && PlanDraft.syncMethods[methodIndex].type === "Ussd";
	const missing = canCountAsZero ? planSelectHtml({ path: `${path}.whenMissing`, label: "If this line is missing", options: PlanRuleMissingOptions, isStructural: true, help: "Choose 0 only if your operator hides a bundle when it is used up." }) : "";
	const advanced = [
		planTextHtml({ path: `${path}.pattern`, label: "Regular expression", isWide: true }),
		rule.target === "Expiry"
			? planTextHtml({ path: `${path}.dateFormat`, label: "Date format", type: "optional", placeholder: "dd/MM/yyyy", help: "Only needed for unusual dates." })
			: planSelectHtml({ path: `${path}.unit`, label: "Unit", type: "optional", options: PlanRuleUnitOptions }),
		planSwitchHtml({ path: `${path}.isRequired`, label: rule.whenMissing === "Zero" ? "The check fails when this line cannot be read" : "The check fails when this is not found", isWide: true }),
	].join("");
	return `
		<li class="mt-part">
			<div class="mt-part-head">
				<div class="min-w-0"><strong class="mt-break">${escapeHtml(getPlanRuleTitle(rule))}</strong> <span data-rule-result="${escapeHtml(rule.id)}"></span></div>
				<button type="button" class="btn btn-danger btn-sm" data-remove-rule="${ruleIndex}" data-method="${methodIndex}" data-key="remove-rule-${escapeHtml(rule.id)}">Remove</button>
			</div>
			<div class="mt-form-grid">${missing}${planDetailsHtml(`rule-${rule.id}`, "Advanced", advanced)}</div>
		</li>`;
}

function planMethodHtml(method, index) {
	const path = `syncMethods.${index}`;
	return planCardHtml(
		method.name || "Balance check",
		`<div class="mt-stack">
			<div class="mt-form-grid">
				${planTextHtml({ path: `${path}.name`, label: "Name" })}
				${method.type === "Ussd" ? planUssdHtml(method, path) : planSmsHtml(path)}
			</div>
			${method.rules.length === 0 ? "" : `<div><h3 class="form-label">Values it reads</h3><ul class="mt-parts">${method.rules.map((rule, ruleIndex) => planRuleHtml(rule, index, ruleIndex)).join("")}</ul></div>`}
			<div data-plan-test="${escapeHtml(method.id)}"></div>
		</div>`,
		{ endHtml: planButtonHtml("remove-method", "Remove", { index, tone: "danger" }) },
	);
}

function planCheckStepHtml() {
	const isFull = PlanDraft.syncMethods.length >= MaxPlanMethods;
	const add = [planButtonHtml("add-ussd", "Dial a code", { isDisabled: isFull }), planButtonHtml("add-sms", "Send a message", { isDisabled: isFull })].join("");
	const intro = `
		${noticeHtml("warning", "warning", "Operator menus can also sell plans. Choose only answers that show a balance. ModemTel stores the text of every answer you choose, and stops without sending anything if that text has changed.")}
		<p class="mt-soft mb-0 mt-3">This is optional. Without it, ModemTel uses its own count. ${PlanDraft.syncMethods.length > 1 ? "A check runs all of these. When one does not work, the values from the others are still saved." : ""}</p>`;
	return [
		planCardHtml("Ask the operator for the balance", intro, { endHtml: add }),
		...PlanDraft.syncMethods.map(planMethodHtml),
		planCardHtml(
			"Check by itself",
			`<div class="mt-form-grid">
				${planNumberHtml({ path: "schedule.everyHours", label: "Every this many hours", help: "0 is off." })}
				${planNumberHtml({ path: "schedule.afterUses", label: "After this many calls and messages", help: "0 is off. Never during a call, and at most every 15 minutes." })}
			</div>`,
		),
	].join("");
}

function getPlanCheckProblem() {
	for (const [index, method] of PlanDraft.syncMethods.entries()) {
		const path = `syncMethods.${index}`;
		const problem = getPlanMethodProblem(method, path);
		if (problem !== null) return problem;
		if (method.rules.length === 0) return [`${path}.${method.type === "Ussd" ? "ussd.code" : "sms.number"}`, "This check does not read any value yet. Test it and mark a value in the reply, or remove it."];
	}
	if (!isWholeNumber(PlanDraft.schedule.everyHours, 0, 720)) return ["schedule.everyHours", "Enter a whole number from 0 to 720."];
	if (!isWholeNumber(PlanDraft.schedule.afterUses, 0, 10000)) return ["schedule.afterUses", "Enter a whole number from 0 to 10,000."];
	return null;
}

function getPlanMethodProblem(method, path) {
	if (!isPlanName(method.name)) return [`${path}.name`, "Enter a name of up to 100 characters."];
	if (method.type === "Ussd" && !/^[*#][\d*#]*#$/.test(method.ussd.code.trim())) return [`${path}.ussd.code`, "Enter a code that starts with * or # and ends with #."];
	if (method.type === "Ussd" && method.ussd.nextPage !== null && !isWholeNumber(method.ussd.nextPage.maxPages, 1, 10)) return [`${path}.ussd.nextPage.maxPages`, "Enter a whole number from 1 to 10."];
	if (method.type === "Sms" && !/^\+?\d{2,20}$/.test(method.sms.number.replace(/[\s().-]/g, ""))) return [`${path}.sms.number`, "Enter the number to send to."];
	if (method.type === "Sms" && (!method.sms.text.trim() || method.sms.text.trim().length > 160)) return [`${path}.sms.text`, "Enter a text of up to 160 characters."];
	if (method.type === "Sms" && !isWholeNumber(method.sms.waitSeconds, 10, 300)) return [`${path}.sms.waitSeconds`, "Enter a whole number from 10 to 300."];
	const emptyRule = method.rules.findIndex((rule) => !rule.pattern.trim());
	return emptyRule === -1 ? null : [`${path}.rules.${emptyRule}.pattern`, "Enter a regular expression, or remove this value."];
}

function getPlanMethodToSend(method) {
	if (method.type !== "Sms" || method.sms.sender.trim()) return method;
	return { ...method, sms: { ...method.sms, sender: method.sms.number } };
}

function addPlanMethod(type) {
	const isUssd = type === "Ussd";
	PlanDraft.syncMethods.push({
		id: createPlanPartId("method"),
		name: isUssd ? "Balance by code" : "Balance by message",
		type: type,
		ussd: isUssd ? { code: "", steps: [], nextPage: null } : null,
		sms: isUssd ? null : { number: "", text: "", sender: "", waitSeconds: 60 },
		rules: [],
	});
}

function undoPlanStep(index) {
	const { ussd } = PlanDraft.syncMethods[index];
	if (ussd.nextPage !== null) ussd.nextPage = null;
	else ussd.steps.pop();
}

// Test
function getCurrentPlanTestRun() {
	return CurrentPlanTest?.run ?? null;
}

function clearPlanTest() {
	CurrentPlanTest = null;
}

function findPlanTestMethod() {
	return PlanDraft?.syncMethods.find((method) => method.id === CurrentPlanTest?.methodId) ?? null;
}

function updatePlanTestRun(run) {
	if (CurrentPlanTest === null) return;
	const isCurrentRun = CurrentPlanTest.run?.id === run.id;
	const isNewRun = IsStartingPlanTest && CurrentPlanTest.run === null && run.methods.some((method) => method.id === CurrentPlanTest.methodId);
	if (!isCurrentRun && !isNewRun) return;
	CurrentPlanTest.run = run;
	renderPlanTest();
}

function getPlanTestSendText(method) {
	if (method.type === "Sms") return `This sends one message to ${method.sms.number || "the number above"}. It can cost money.`;
	const answers = method.ussd.steps.map((step) => `${step.answer} (${step.expect})`);
	return `This dials ${method.ussd.code || "the code above"}${answers.length === 0 ? "" : ` and answers ${answers.join(", ")}`}.`;
}

function planOptionsHtml(run) {
	const page = run.methods[0]?.pages.at(-1);
	if (run.status === "Running" || !page || page.answer !== null || page.options.length === 0 || run.methods[0].pages.length > MaxPlanMenuSteps) return "";
	const { nextPage } = findPlanTestMethod().ussd ?? {};
	const buttons = page.options.map((option, index) => {
		const text = `${option.answer}. ${option.label}`;
		return `<button type="button" class="btn btn-secondary btn-sm mt-option" data-pick-option="${index}" data-key="option-${index}"><bdi>${escapeHtml(text)}</bdi></button>`;
	});
	const nextOption = page.options.findIndex((option) => /next|more|\u0627\u0644\u062a\u0627\u0644\u064a|\u0627\u0644\u0645\u0632\u064a\u062f/i.test(option.label));
	const next = nextOption === -1 || nextPage ? "" : `<button type="button" class="btn btn-secondary btn-sm" data-pick-next="${nextOption}" data-key="next-pages">Also read the next pages</button>`;
	return `
		<div>
			<h3 class="form-label">Go deeper in this menu</h3>
			<p class="mt-soft mt-small">Choosing sends nothing yet. It adds the answer to the list above, and the next test sends it.</p>
			<div class="mt-chips">${buttons.join("")}${next}</div>
		</div>`;
}

function getPlanTargetOptions() {
	const options = [];
	for (const bundle of PlanDraft.bundles) {
		for (const [target, label] of Object.entries(PlanRuleTargets)) {
			if (bundle.isUnlimited && target.startsWith("Bundle")) continue;
			options.push({ value: `${target}|${bundle.id}`, label: `${bundle.name}: ${label}` });
		}
	}
	return [...options, { value: "Credit|", label: "Credit on the SIM card" }, { value: "Expiry|", label: "End date of the plan" }, { value: "NothingActive|", label: "Nothing active, so every bundle is 0" }];
}

function planPickValueHtml(run) {
	const text = run.methods[0]?.text;
	if (run.status === "Running" || !text) return "";
	return `
		<div class="mt-stack">
			<div>
				<label class="form-label" for="planReplyText">Mark a value in the reply</label>
				<textarea class="form-control mt-reply-text" id="planReplyText" data-reply-text rows="${Math.min(12, text.split("\n").length + 1)}" dir="auto" readonly>${escapeHtml(text)}</textarea>
				<div class="form-text">Select only the number, the date, or the sentence that says nothing is active. Then say what it is.</div>
			</div>
			<div class="mt-field-action">
				<select class="form-select w-auto flex-grow-1" data-reply-target aria-label="What the marked text is">${getPlanTargetOptions()
					.map((option) => `<option value="${escapeHtml(option.value)}">${escapeHtml(option.label)}</option>`)
					.join("")}</select>
				<button type="button" class="btn btn-secondary" data-add-rule data-key="add-rule">Read this value</button>
			</div>
			<div class="invalid-feedback" data-reply-error role="alert"></div>
		</div>`;
}

function planApplyHtml(run) {
	if (run.status !== "Succeeded" || !run.methods[0]?.rules.some((rule) => rule.isFound)) return "";
	const isUnsaved = hasUnsavedPlanChanges();
	return `
		<div class="mt-field-action align-items-center">
			<button type="button" class="btn btn-primary" data-apply-test data-key="apply" ${isUnsaved || IsApplyingPlanTest ? "disabled" : ""}>Use these values</button>
			<span class="mt-soft mt-small">${isUnsaved ? "Save the plan first, then test again." : "The test has changed nothing so far."}</span>
		</div>`;
}

function getPlanRuleResultHtml(ruleId) {
	const result = CurrentPlanTest?.run?.methods[0]?.rules.find((rule) => rule.ruleId === ruleId);
	if (!result || CurrentPlanTest.run.status === "Running") return "";
	if (result.isFound) return badgeHtml(`Found ${result.value}`, "success");
	if (result.isZeroConcluded) return `<span class="d-block mt-small mt-text-warning mt-break">${escapeHtml(getPlanZeroText(result))}</span>`;
	return `${badgeHtml("Not found", "danger")}${result.message ? `<span class="d-block mt-small mt-break">${escapeHtml(toSentence(result.message))}</span>` : ""}`;
}

function renderPlanTest() {
	if (PlanDraft === null || CurrentPlanStep !== "check") return;
	const activeRun = getCurrentPlanTestRun();
	const isBusy = IsStartingPlanTest || activeRun?.status === "Running";
	planStepBody.find("[data-plan-test]").each((index, element) => {
		const method = PlanDraft.syncMethods.find((current) => current.id === element.dataset.planTest);
		const run = CurrentPlanTest?.methodId === method.id ? activeRun : null;
		const isRunning = run?.status === "Running";
		setHtml(
			$(element),
			`<div class="mt-stack">
				<div class="mt-field-action align-items-center">
					${isRunning ? '<button type="button" class="btn btn-secondary" data-cancel-test data-key="cancel-test">Stop the test</button>' : `<button type="button" class="btn btn-secondary" data-start-test="${escapeHtml(method.id)}" data-key="start-${escapeHtml(method.id)}" ${isBusy ? "disabled" : ""}>Test</button>`}
					<span class="mt-soft mt-small mt-break" data-test-text>${escapeHtml(getPlanTestSendText(method))}</span>
				</div>
				${run === null ? "" : `${planRunHtml(run)}${planOptionsHtml(run)}${planPickValueHtml(run)}${planApplyHtml(run)}`}
			</div>`,
		);
	});
	planStepBody.find("[data-rule-result]").each((index, element) => {
		setHtml($(element), getPlanRuleResultHtml(element.dataset.ruleResult));
	});
}

async function startPlanTest(methodId) {
	const index = PlanDraft.syncMethods.findIndex((method) => method.id === methodId);
	const problem = getPlanMethodProblem(PlanDraft.syncMethods[index], `syncMethods.${index}`);
	if (problem !== null) {
		showPlanProblem({ step: "check", path: problem[0], message: problem[1] });
		return;
	}

	const test = { methodId: methodId, run: null };
	CurrentPlanTest = test;
	IsStartingPlanTest = true;
	renderPlanTest();
	try {
		const run = await StartPlanTestToAPI(CurrentPlanNumberId, { method: getPlanMethodToSend(PlanDraft.syncMethods[index]), bundles: hasUnsavedPlanChanges() ? PlanDraft.bundles : null });
		if (CurrentPlanTest === test && test.run === null) test.run = run;
	} catch (error) {
		showError("The test could not start.", error);
	} finally {
		IsStartingPlanTest = false;
		renderPlanTest();
	}
}

async function cancelPlanTest() {
	const runId = getCurrentPlanTestRun()?.id;
	if (!runId) return;
	try {
		await CancelPlanRunToAPI(runId);
	} catch (error) {
		showError("The test could not be stopped.", error);
	}
}

function getPickedPlanOption(index) {
	return getCurrentPlanTestRun().methods[0].pages.at(-1).options[index];
}

function getShownPlanSteps() {
	const oldSteps = findPlanTestMethod().ussd.steps;
	return getCurrentPlanTestRun()
		.methods[0].pages.slice(0, -1)
		.map((page, index) => {
			const expect = page.options.find((option) => option.answer === page.answer)?.label ?? "";
			const isSameStep = oldSteps[index]?.answer === page.answer && oldSteps[index].expect === expect;
			return { answer: page.answer, expect: expect, pageText: isSameStep ? oldSteps[index].pageText : null };
		});
}

function finishPlanPick() {
	CurrentPlanTest.run = null;
	const { methodId } = CurrentPlanTest;
	renderPlanStep();
	planStepBody.find(`[data-start-test="${CSS.escape(methodId)}"]`).trigger("focus");
}

function pickPlanOption(index) {
	const { answer, label } = getPickedPlanOption(index);
	const { ussd } = findPlanTestMethod();
	ussd.steps = [...getShownPlanSteps(), { answer: answer, expect: label, pageText: null }];
	ussd.nextPage = null;
	finishPlanPick();
}

function pickPlanNextPage(index) {
	const { answer, label } = getPickedPlanOption(index);
	const { ussd } = findPlanTestMethod();
	ussd.steps = getShownPlanSteps();
	ussd.nextPage = { answer: answer, expect: label, maxPages: 3 };
	finishPlanPick();
}

async function addPlanRule(area) {
	if (IsSuggestingPlanRule) return;
	const reply = area.find("[data-reply-text]")[0];
	const errorElement = area.find("[data-reply-error]");
	const [target, bundleId] = area.find("[data-reply-target]").val().split("|");
	const start = reply.selectionStart;
	const length = reply.selectionEnd - start;
	errorElement.text(length === 0 ? "First select the value in the reply above." : "").toggleClass("d-block", length === 0);
	if (length === 0) return;

	const method = findPlanTestMethod();
	const bundle = PlanDraft.bundles.find((current) => current.id === bundleId);
	IsSuggestingPlanRule = true;
	try {
		const suggestion = await SuggestPlanRuleToAPI({ text: reply.value, start: start, length: length, target: target, kind: bundle?.kind ?? null });
		if (!PlanDraft?.syncMethods.includes(method)) return;
		const replaced = method.rules.find((rule) => rule.target === target && rule.bundleId === (bundleId || null));
		method.rules = method.rules.filter((rule) => rule.target !== target || rule.bundleId !== (bundleId || null));
		method.rules.push({ id: createPlanPartId("rule"), target: target, bundleId: bundleId || null, pattern: suggestion.pattern, unit: suggestion.unit, dateFormat: suggestion.dateFormat, isRequired: target !== "NothingActive", whenMissing: replaced?.whenMissing ?? "Error" });
		renderPlanStep();
		showSuccess(suggestion.preview ? `ModemTel will read "${suggestion.preview}". Test again to check it.` : "Value added. Test again to check it.");
	} catch (error) {
		errorElement.text(error.message).addClass("d-block");
	} finally {
		IsSuggestingPlanRule = false;
	}
}

async function applyPlanTest() {
	const run = getCurrentPlanTestRun();
	if (IsApplyingPlanTest || run === null) return;
	IsApplyingPlanTest = true;
	renderPlanTest();
	try {
		setPlanItem(await ApplyPlanRunToAPI(run.id));
		showSuccess("Balance updated.");
		goToRoute("plans", run.phoneNumberId);
	} catch (error) {
		showError("The values could not be used.", error);
	} finally {
		IsApplyingPlanTest = false;
		renderPlanTest();
	}
}

function bindPlanMethods() {
	PlanActions["add-ussd"] = () => addPlanMethod("Ussd");
	PlanActions["add-sms"] = () => addPlanMethod("Sms");
	PlanActions["remove-method"] = (index) => PlanDraft.syncMethods.splice(index, 1);
	PlanActions["undo-step"] = undoPlanStep;
	planStepBody.on("click", "[data-remove-rule]", (event) => {
		const { method, removeRule } = event.currentTarget.dataset;
		PlanDraft.syncMethods[Number(method)].rules.splice(Number(removeRule), 1);
		renderPlanStep();
	});
	planStepBody.on("input", '[data-plan-path^="syncMethods."]', renderPlanTest);
}

function bindPlanTest() {
	planStepBody.on("click", "[data-start-test]", (event) => startPlanTest(event.currentTarget.dataset.startTest));
	planStepBody.on("click", "[data-cancel-test]", cancelPlanTest);
	planStepBody.on("click", "[data-pick-option]", (event) => pickPlanOption(Number(event.currentTarget.dataset.pickOption)));
	planStepBody.on("click", "[data-pick-next]", (event) => pickPlanNextPage(Number(event.currentTarget.dataset.pickNext)));
	planStepBody.on("click", "[data-add-rule]", (event) => addPlanRule($(event.currentTarget).closest("[data-plan-test]")));
	planStepBody.on("click", "[data-apply-test]", applyPlanTest);
}

/** Init **/

function initPlanBalanceCheckTab() {
	bindPlanMethods();
	bindPlanTest();
}
