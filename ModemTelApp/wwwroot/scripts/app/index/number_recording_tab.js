/** Global Variables & State **/

let CurrentNumberRecordingData = null;
let VoicesList = null;
let voicesError = null;
let IsSavingNumberRecording = false;

/** Constants **/

const MaxAnnouncementLength = 500;

/** Change Helpers **/

const NumberRecordingChanges = ChangesHelper.define({
	incoming: "boolean",
	outgoing: "boolean",
	isEnabled: "boolean",
	text: "text",
	voice: "enum",
});

/** Element Selectors **/

const numberRecordingForm = numbersPage.find("#numberRecordingForm");
const numberRecordingFields = numberRecordingForm.find("#numberRecordingFields");
const recordIncomingCheck = numberRecordingForm.find("#recordIncomingCheck");
const recordOutgoingCheck = numberRecordingForm.find("#recordOutgoingCheck");
const announcementCheck = numberRecordingForm.find("#announcementCheck");
const announcementVoiceNote = numberRecordingForm.find("#announcementVoiceNote");
const announcementFields = numberRecordingForm.find("#announcementFields");
const announcementTextInput = numberRecordingForm.find("#announcementTextInput");
const announcementLanguageSelect = numberRecordingForm.find("#announcementLanguageSelect");
const announcementVoiceSelect = numberRecordingForm.find("#announcementVoiceSelect");
const announcementVoiceWarning = numberRecordingForm.find("#announcementVoiceWarning");
const AnnouncementVoicePicker = new VoicePicker({ languageSelect: announcementLanguageSelect, voiceSelect: announcementVoiceSelect, warning: announcementVoiceWarning });
const saveNumberRecordingButton = numberRecordingForm.find("#saveNumberRecordingButton");

/** API Functions **/

function FetchVoicesFromAPI() {
	return sendDashboardRequest("GET", "/app/voices");
}

function SaveNumberRecordingToAPI(id, recording) {
	return sendDashboardRequest("PUT", `/app/phone-numbers/${encodeURIComponent(id)}/recording`, recording);
}

/** Functions **/

function getNumberRecordingData({ incoming, outgoing, announcement }) {
	return { incoming, outgoing, isEnabled: announcement.isEnabled, text: announcement.text ?? "", voice: announcement.voice ?? null };
}

function updateAnnouncementFields() {
	const isOn = announcementCheck.prop("checked");
	const hasVoice = VoicesList !== null && VoicesList.length > 0;
	const isLoading = VoicesList === null && voicesError === null;
	announcementCheck.prop("disabled", !hasVoice && !isOn);
	announcementFields.prop("hidden", !isOn);
	const problem = VoicesList === null ? "The voices could not be loaded." : "No voice is installed on the server, so nothing can be spoken.";
	const note = hasVoice || isLoading ? "" : isOn ? `${problem} Calls of this number may not be recorded.` : problem;
	announcementVoiceNote.text(note).prop("hidden", note === "");
}

function fillNumberRecordingForm(data) {
	CurrentNumberRecordingData = data;
	recordIncomingCheck.prop("checked", data.incoming);
	recordOutgoingCheck.prop("checked", data.outgoing);
	announcementCheck.prop("checked", data.isEnabled);
	announcementTextInput.val(data.text);
	AnnouncementVoicePicker.setValue(data.voice);
	setFieldError(announcementTextInput, null);
	updateAnnouncementFields();
	checkNumberRecordingHasChanges();
}

function checkNumberRecordingHasChanges() {
	if (CurrentNumberRecordingData === null) return { hasChanges: false };
	const result = NumberRecordingChanges.compare(
		CurrentNumberRecordingData,
		{
			incoming: () => recordIncomingCheck.prop("checked"),
			outgoing: () => recordOutgoingCheck.prop("checked"),
			isEnabled: () => announcementCheck.prop("checked"),
			text: () => announcementTextInput.val().trim(),
			voice: () => AnnouncementVoicePicker.getValue(),
		},
		{ build: true },
	);
	saveNumberRecordingButton.prop("disabled", !result.hasChanges || IsSavingNumberRecording);
	return result;
}

function validateNumberRecording() {
	const length = announcementTextInput.val().trim().length;
	const isValid = !announcementCheck.prop("checked") || (length > 0 && length <= MaxAnnouncementLength);
	return setFieldError(announcementTextInput, isValid ? null : `Enter a text of up to ${MaxAnnouncementLength} characters.`);
}

async function saveNumberRecording() {
	const { hasChanges, changes } = checkNumberRecordingHasChanges();
	if (!hasChanges || IsSavingNumberRecording) return;
	if (!validateNumberRecording()) {
		announcementTextInput.trigger("focus");
		return;
	}

	const id = CurrentEditNumberId;
	const { incoming, outgoing, ...announcement } = changes;
	IsSavingNumberRecording = true;
	numberRecordingFields.prop("disabled", true);
	setButtonBusy(saveNumberRecordingButton, true);
	try {
		const saved = await SaveNumberRecordingToAPI(id, { incoming, outgoing, announcement });
		PhoneNumbersList = replaceInList(PhoneNumbersList ?? [], saved, "id");
		if (id === CurrentEditNumberId) fillNumberRecordingForm(getNumberRecordingData(saved.recording));
		showSuccess("Recording settings saved.");
		$(document).trigger("data:numbers");
	} catch (error) {
		showError("The recording settings could not be saved.", error);
	} finally {
		IsSavingNumberRecording = false;
		numberRecordingFields.prop("disabled", false);
		setButtonBusy(saveNumberRecordingButton, false);
		checkNumberRecordingHasChanges();
	}
}

async function loadVoices() {
	try {
		VoicesList = await FetchVoicesFromAPI();
		voicesError = null;
	} catch (error) {
		voicesError = error;
	}
	AnnouncementVoicePicker.setVoices(VoicesList);
	updateAnnouncementFields();
	checkNumberRecordingHasChanges();
}

function fillNumberRecording(phoneNumber) {
	const recording = phoneNumber?.recording ?? null;
	numberRecordingForm.prop("hidden", recording === null);
	if (recording === null) return;
	const data = getNumberRecordingData(recording);
	if (CurrentNumberRecordingData === null) {
		fillNumberRecordingForm(data);
		loadVoices();
		return;
	}
	const isChangedElsewhere = NumberRecordingChanges.compare(CurrentNumberRecordingData, data).hasChanges;
	if (isChangedElsewhere && !IsSavingNumberRecording && !checkNumberRecordingHasChanges().hasChanges) fillNumberRecordingForm(data);
}

function bindNumberRecording() {
	announcementLanguageSelect.on("change", () => AnnouncementVoicePicker.changeLanguage());
	announcementVoiceSelect.on("change", () => AnnouncementVoicePicker.updateWarning());
	numberRecordingForm.on("input change", () => {
		updateAnnouncementFields();
		checkNumberRecordingHasChanges();
		if (announcementTextInput.hasClass("is-invalid")) validateNumberRecording();
	});
	numberRecordingForm.on("submit", (event) => {
		event.preventDefault();
		saveNumberRecording();
	});
}

/** Init **/

function initNumberRecordingTab() {
	bindNumberRecording();
}
