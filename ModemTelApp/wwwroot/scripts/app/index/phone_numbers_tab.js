/** Global Variables & State **/

let CurrentEditNumberId = null;
let CurrentEditNumberData = null;
let IsSavingNumber = false;

/** Constants **/

const NewNumberId = "new";
const NewNumberData = {
	friendlyName: "",
	countryCode: null,
	phoneNumber: "",
	isActive: true,
	canMakeCalls: true,
	canReceiveCalls: true,
	canSendSms: true,
	canReceiveSms: true,
	incomingCallWebhookUrl: "",
	incomingSMSWebhookUrl: "",
};

/** Change Helpers **/

const NumberChanges = ChangesHelper.define({
	friendlyName: "text",
	countryCode: "enum",
	phoneNumber: "text",
	isActive: "boolean",
	canMakeCalls: "boolean",
	canReceiveCalls: "boolean",
	canSendSms: "boolean",
	canReceiveSms: "boolean",
	incomingCallWebhookUrl: "text",
	incomingSMSWebhookUrl: "text",
});

/** Element Selectors **/

const numbersPage = $("#numbersPage");

// List
const numbersListView = numbersPage.find("#numbersListView");
const numbersSearchInput = numbersPage.find("#numbersSearchInput");
const numbersList = numbersPage.find("#numbersList");

// Manager
const numberManagerView = numbersPage.find("#numberManagerView");
const numberManagerName = numbersPage.find("#numberManagerName");
const numberManagerState = numbersPage.find("#numberManagerState");
const numberManagerMessage = numbersPage.find("#numberManagerMessage");
const numberManagerBody = numbersPage.find("#numberManagerBody");

// Manager Form
const numberForm = numbersPage.find("#numberForm");
const numberFields = numbersPage.find("[data-number-fields]");
const numberFriendlyNameInput = numbersPage.find("#numberFriendlyNameInput");
const numberCountrySelect = numbersPage.find("#numberCountrySelect");
const numberNumberInput = numbersPage.find("#numberNumberInput");
const numberModemField = numbersPage.find("#numberModemField");
const numberModemValue = numbersPage.find("#numberModemValue");
const numberPermissionsCard = numbersPage.find("#numberPermissionsCard");
const numberIsActiveCheck = numbersPage.find("#numberIsActiveCheck");
const numberCanMakeCallsCheck = numbersPage.find("#numberCanMakeCallsCheck");
const numberCanReceiveCallsCheck = numbersPage.find("#numberCanReceiveCallsCheck");
const numberCanSendSmsCheck = numbersPage.find("#numberCanSendSmsCheck");
const numberCanReceiveSmsCheck = numbersPage.find("#numberCanReceiveSmsCheck");
const numberCallWebhookInput = numbersPage.find("#numberCallWebhookInput");
const numberSmsWebhookInput = numbersPage.find("#numberSmsWebhookInput");
const saveNumberButton = numbersPage.find("#saveNumberButton");

// Manager Delete
const numberDeleteCard = numbersPage.find("#numberDeleteCard");
const numberDeleteNote = numbersPage.find("#numberDeleteNote");
const deleteNumberButton = numbersPage.find("#deleteNumberButton");

/** API Functions **/

function CreatePhoneNumberToAPI(phoneNumber) {
	return sendDashboardRequest("POST", "/app/phone-numbers", phoneNumber);
}

function UpdatePhoneNumberToAPI(id, phoneNumber) {
	return sendDashboardRequest("PUT", `/app/phone-numbers/${encodeURIComponent(id)}`, phoneNumber);
}

function DeletePhoneNumberToAPI(id) {
	return sendDashboardRequest("DELETE", `/app/phone-numbers/${encodeURIComponent(id)}`);
}

/** Functions **/

// List
function getNumberModemTitle(phoneNumber) {
	if (!phoneNumber.modemIMEI) return null;
	const modem = findModem(phoneNumber.modemIMEI);
	return modem === null ? phoneNumber.modemIMEI : getModemTitle(modem);
}

function numberStateBadgeHtml(phoneNumber) {
	if (phoneNumber.isInUse) return badgeHtml("In a call", "success");
	if (!phoneNumber.isActive) return badgeHtml("Off");
	return phoneNumber.modemIMEI ? badgeHtml("Active", "success") : badgeHtml("No modem", "warning");
}

function matchesNumberSearch(phoneNumber, search) {
	if (search === "") return true;
	const digits = search.replace(/\D/g, "");
	const texts = [phoneNumber.friendlyName, phoneNumber.number, formatPhoneNumber(phoneNumber), getNumberModemTitle(phoneNumber)];
	const fullNumber = formatPhoneNumber(phoneNumber).replace(/\D/g, "");
	return texts.some((text) => text?.toLowerCase().includes(search)) || (digits.length > 2 && fullNumber.includes(digits));
}

function createNumberRowHtml(phoneNumber) {
	const modemTitle = getNumberModemTitle(phoneNumber);
	const webhooks = [phoneNumber.incomingCallEventWebhookUrl && "Calls", phoneNumber.incomingSMSEventWebhookUrl && "Messages"].filter(Boolean).join(", ");
	return `
		<tr data-open>
			<td data-lead><div>
				<a class="mt-cell-main" href="${escapeHtml(getRouteHash({ name: "numbers", params: [phoneNumber.id] }))}" data-open-trigger data-key="${escapeHtml(phoneNumber.id)}">${escapeHtml(getPhoneNumberTitle(phoneNumber))}</a>
				<span class="mt-cell-sub mt-num">${escapeHtml(formatPhoneNumber(phoneNumber))}</span>
			</div></td>
			<td data-label="Status">${numberStateBadgeHtml(phoneNumber)}</td>
			<td data-label="Modem"><div>${modemTitle === null ? '<span class="mt-soft">None</span>' : `<span class="mt-break">${escapeHtml(modemTitle)}</span>`}</div></td>
			<td data-label="Webhooks">${webhooks === "" ? '<span class="mt-soft">None</span>' : webhooks}</td>
			<td data-label="Plan"><a href="${escapeHtml(getRouteHash({ name: "plans", params: [phoneNumber.id] }))}" data-key="plan-${escapeHtml(phoneNumber.id)}">${planStatusBadgeHtml(findPlanItem(phoneNumber.id))}</a></td>
		</tr>`;
}

function fillNumbersList() {
	if (PhoneNumbersList === null) {
		setHtml(numbersList, phoneNumbersListError === null ? skeletonHtml(6) : errorStateHtml("Phone numbers could not be loaded", phoneNumbersListError));
		return;
	}
	if (PhoneNumbersList.length === 0) {
		setHtml(
			numbersList,
			stateHtml({
				icon: "number",
				title: "No phone numbers yet",
				text: "Add the number of a SIM card, then assign it to the modem that holds the card.",
				actionHtml: '<a href="#numbers/new" class="btn btn-primary">Add number</a>',
			}),
		);
		return;
	}
	const search = numbersSearchInput.val().trim().toLowerCase();
	const phoneNumbers = PhoneNumbersList.filter((phoneNumber) => matchesNumberSearch(phoneNumber, search));
	setHtml(
		numbersList,
		phoneNumbers.length === 0
			? stateHtml({ icon: "search", title: "No phone number matches your search" })
			: `<table class="mt-table">
				<thead><tr><th scope="col">Number</th><th scope="col">Status</th><th scope="col">Modem</th><th scope="col">Webhooks</th><th scope="col">Plan</th></tr></thead>
				<tbody>${phoneNumbers.map(createNumberRowHtml).join("")}</tbody>
			</table>`,
	);
}

// Manager
function isNewNumber() {
	return CurrentEditNumberId === NewNumberId;
}

function getNumberFormData(phoneNumber) {
	return {
		friendlyName: phoneNumber.friendlyName,
		countryCode: phoneNumber.countryCode,
		phoneNumber: phoneNumber.number,
		isActive: phoneNumber.isActive,
		canMakeCalls: phoneNumber.canMakeCalls,
		canReceiveCalls: phoneNumber.canReceiveCalls,
		canSendSms: phoneNumber.canSendSms,
		canReceiveSms: phoneNumber.canReceiveSms,
		incomingCallWebhookUrl: phoneNumber.incomingCallEventWebhookUrl ?? "",
		incomingSMSWebhookUrl: phoneNumber.incomingSMSEventWebhookUrl ?? "",
	};
}

function fillNumberForm(data) {
	CurrentEditNumberData = data;
	numberFriendlyNameInput.val(data.friendlyName);
	numberCountrySelect.val(data.countryCode ?? "");
	numberNumberInput.val(data.phoneNumber);
	numberIsActiveCheck.prop("checked", data.isActive);
	numberCanMakeCallsCheck.prop("checked", data.canMakeCalls);
	numberCanReceiveCallsCheck.prop("checked", data.canReceiveCalls);
	numberCanSendSmsCheck.prop("checked", data.canSendSms);
	numberCanReceiveSmsCheck.prop("checked", data.canReceiveSms);
	numberCallWebhookInput.val(data.incomingCallWebhookUrl);
	numberSmsWebhookInput.val(data.incomingSMSWebhookUrl);
	for (const input of [numberFriendlyNameInput, numberCountrySelect, numberNumberInput, numberCallWebhookInput, numberSmsWebhookInput]) setFieldError(input, null);
	checkNumberHasChanges();
}

function checkNumberHasChanges() {
	if (CurrentEditNumberData === null) return { hasChanges: false };
	const result = NumberChanges.compare(
		CurrentEditNumberData,
		{
			friendlyName: () => numberFriendlyNameInput.val().trim(),
			countryCode: () => numberCountrySelect.val() || null,
			phoneNumber: () => numberNumberInput.val().trim(),
			isActive: () => numberIsActiveCheck.prop("checked"),
			canMakeCalls: () => numberCanMakeCallsCheck.prop("checked"),
			canReceiveCalls: () => numberCanReceiveCallsCheck.prop("checked"),
			canSendSms: () => numberCanSendSmsCheck.prop("checked"),
			canReceiveSms: () => numberCanReceiveSmsCheck.prop("checked"),
			incomingCallWebhookUrl: () => numberCallWebhookInput.val().trim(),
			incomingSMSWebhookUrl: () => numberSmsWebhookInput.val().trim(),
		},
		{ build: true },
	);
	saveNumberButton.prop("disabled", !result.hasChanges || IsSavingNumber);
	return result;
}

function validateWebhookInput(input) {
	const value = input.val().trim();
	return setFieldError(input, value === "" || isWebUrl(value) ? null : "Enter a full URL that starts with http:// or https://.");
}

function validateNumberForm() {
	const number = numberNumberInput.val().trim();
	const checks = [
		setFieldError(numberFriendlyNameInput, numberFriendlyNameInput.val().trim() === "" ? "Enter a name for this number." : null),
		setFieldError(numberCountrySelect, numberCountrySelect.val() ? null : "Choose the country."),
		setFieldError(numberNumberInput, number === "" ? "Enter the phone number." : /^[+\d][\d\s().-]*$/.test(number) ? null : "Use digits only."),
		validateWebhookInput(numberCallWebhookInput),
		validateWebhookInput(numberSmsWebhookInput),
	];
	return checks.every((isValid) => isValid);
}

function setNumberBusy(isBusy) {
	IsSavingNumber = isBusy;
	numberFields.prop("disabled", isBusy);
	setButtonBusy(saveNumberButton, isBusy);
	deleteNumberButton.prop("disabled", isBusy);
}

function getNumberUpdate(changes) {
	const isSameNumber = changes.countryCode === CurrentEditNumberData.countryCode && changes.phoneNumber === CurrentEditNumberData.phoneNumber;
	if (!isSameNumber) return changes;
	const { countryCode, phoneNumber, ...rest } = changes;
	return rest;
}

async function saveNumber() {
	const { hasChanges, changes } = checkNumberHasChanges();
	if (!hasChanges || IsSavingNumber) return;
	if (!validateNumberForm()) {
		numberForm.find(".is-invalid").first().trigger("focus");
		return;
	}

	const id = CurrentEditNumberId;
	const isNew = isNewNumber();
	setNumberBusy(true);
	try {
		const saved = await (isNew
			? CreatePhoneNumberToAPI({
					friendlyName: changes.friendlyName,
					countryCode: changes.countryCode,
					phoneNumber: changes.phoneNumber,
					isActive: changes.isActive,
					incomingCallWebhookUrl: changes.incomingCallWebhookUrl,
					incomingSMSWebhookUrl: changes.incomingSMSWebhookUrl,
				})
			: UpdatePhoneNumberToAPI(id, getNumberUpdate(changes)));
		PhoneNumbersList = replaceInList(PhoneNumbersList ?? [], saved, "id");
		showSuccess(isNew ? "Phone number added." : "Phone number saved.");
		if (id === CurrentEditNumberId) {
			fillNumberForm(getNumberFormData(saved));
			if (isNew) goToRoute("numbers", saved.id);
		}
		$(document).trigger("data:numbers");
		loadPlans();
	} catch (error) {
		showError(isNew ? "The phone number could not be added." : "The phone number could not be saved.", error);
	} finally {
		setNumberBusy(false);
		checkNumberHasChanges();
		updateNumberDeleteCard();
	}
}

async function deleteNumber() {
	const phoneNumber = findPhoneNumber(CurrentEditNumberId);
	if (phoneNumber === null || IsSavingNumber) return;
	const isConfirmed = await new BootstrapConfirmDialog({
		title: `Delete ${getPhoneNumberTitle(phoneNumber)}?`,
		message: "The number and its plan are removed. Its call and message history and its recordings stay.",
		confirmText: "Delete",
		confirmButtonClass: "btn-danger",
	}).show();
	if (!isConfirmed) return;

	setNumberBusy(true);
	try {
		await DeletePhoneNumberToAPI(phoneNumber.id);
		CurrentEditNumberData = null;
		showSuccess("Phone number deleted.");
		if (CurrentEditNumberId === phoneNumber.id) goToRoute("numbers");
		PhoneNumbersList = PhoneNumbersList.filter((current) => current.id !== phoneNumber.id);
		$(document).trigger("data:numbers");
	} catch (error) {
		showError("The phone number could not be deleted.", error);
	} finally {
		setNumberBusy(false);
		checkNumberHasChanges();
		updateNumberDeleteCard();
	}
}

function updateNumberDeleteCard() {
	const phoneNumber = findPhoneNumber(CurrentEditNumberId);
	const hasModem = Boolean(phoneNumber?.modemIMEI);
	numberDeleteCard.prop("hidden", phoneNumber === null);
	deleteNumberButton.prop("disabled", hasModem || IsSavingNumber);
	numberDeleteNote.text(hasModem ? "First remove it from its modem." : "Its call and message history and its recordings stay.");
}

function showNumberManagerMessage(html) {
	setHtml(numberManagerMessage, html);
	numberManagerMessage.prop("hidden", html === "");
	numberManagerBody.prop("hidden", html !== "");
}

function updateNumberModemField(phoneNumber) {
	const modemTitle = phoneNumber === null ? null : getNumberModemTitle(phoneNumber);
	numberModemField.prop("hidden", phoneNumber === null);
	setHtml(
		numberModemValue,
		modemTitle === null
			? '<span class="mt-soft">None. Choose this number in the configuration of a modem.</span>'
			: `<a href="${escapeHtml(getRouteHash({ name: "modems", params: [phoneNumber.modemIMEI, "configuration"] }))}" class="mt-break" data-key="modem">${escapeHtml(modemTitle)}</a>`,
	);
}

function fillNumberManager() {
	const phoneNumber = findPhoneNumber(CurrentEditNumberId);
	if (!isNewNumber() && phoneNumber === null) {
		numberManagerName.text("Phone number");
		setHtml(numberManagerState, "");
		if (PhoneNumbersList !== null) {
			showNumberManagerMessage(stateHtml({ icon: "number", title: "Phone number not found", text: "It may have been deleted." }));
		} else {
			showNumberManagerMessage(phoneNumbersListError === null ? skeletonHtml(6) : errorStateHtml("The phone number could not be loaded", phoneNumbersListError));
		}
		return;
	}

	showNumberManagerMessage("");
	numberManagerName.text(isNewNumber() ? "Add phone number" : getPhoneNumberTitle(phoneNumber));
	setHtml(numberManagerState, isNewNumber() ? "" : numberStateBadgeHtml(phoneNumber));
	saveNumberButton.contents().last().replaceWith(isNewNumber() ? "Add number" : "Save changes");
	numberPermissionsCard.prop("hidden", isNewNumber());
	updateNumberModemField(phoneNumber);
	updateNumberDeleteCard();
	fillNumberRecording(phoneNumber);

	const data = isNewNumber() ? NewNumberData : getNumberFormData(phoneNumber);
	if (CurrentEditNumberData === null) {
		fillNumberForm(data);
		return;
	}
	const isChangedElsewhere = NumberChanges.compare(CurrentEditNumberData, data).hasChanges;
	if (isChangedElsewhere && !IsSavingNumber && !checkNumberHasChanges().hasChanges) fillNumberForm(data);
}

function renderNumbersPage() {
	if (CurrentRoute?.name !== "numbers") return;
	if (CurrentEditNumberId === null) {
		fillNumbersList();
	} else {
		fillNumberManager();
	}
}

function showNumbersPage([id = null]) {
	if (id !== CurrentEditNumberId) {
		CurrentEditNumberData = null;
		CurrentNumberRecordingData = null;
	}
	CurrentEditNumberId = id;
	numbersListView.prop("hidden", id !== null);
	numberManagerView.prop("hidden", id === null);
	renderNumbersPage();
}

function hideNumbersPage() {
	CurrentEditNumberId = null;
	CurrentEditNumberData = null;
	CurrentNumberRecordingData = null;
}

function hasUnsavedNumberChanges(nextRoute) {
	if (nextRoute?.name === "numbers" && nextRoute.params[0] === CurrentEditNumberId) return false;
	return checkNumberHasChanges().hasChanges || checkNumberRecordingHasChanges().hasChanges;
}

function fillCountryOptions() {
	const countries = Object.keys(CountriesList)
		.map((code) => ({ value: code, label: `${CountriesList[code].Country} (${getDialingCode(code)})` }))
		.sort((first, second) => first.label.localeCompare(second.label));
	fillSelect(numberCountrySelect, [{ value: "", label: "Choose a country" }, ...countries]);
}

function bindNumbersList() {
	numbersSearchInput.on("input", fillNumbersList);
	$(document).on("data:numbers data:modems data:plans", renderNumbersPage);
	numbersList.add(numberManagerMessage).on("click", '[data-action="retry"]', loadPhoneNumbers);
}

function bindNumberForm() {
	numberForm.on("input change", (event) => {
		checkNumberHasChanges();
		const input = $(event.target);
		if (input.hasClass("is-invalid")) setFieldError(input, null);
	});
	numberForm.on("submit", (event) => {
		event.preventDefault();
		saveNumber();
	});
	deleteNumberButton.on("click", deleteNumber);
}

/** Init **/

function initPhoneNumbersTab() {
	registerDashboardPage("numbers", { elementId: "numbersPage", title: "Phone numbers", show: showNumbersPage, hide: hideNumbersPage, hasUnsavedChanges: hasUnsavedNumberChanges });
	fillCountryOptions();
	bindNumbersList();
	bindNumberForm();
}
