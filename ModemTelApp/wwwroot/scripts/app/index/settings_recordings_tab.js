/** Change Helpers **/

const RecordingSettingsChanges = ChangesHelper.define({
	recordingRetentionDays: { kind: "number", emptyAs: 0 },
});

/** Element Selectors **/

const recordingSettingsForm = $("#recordingSettingsForm");
const recordingRetentionCheck = recordingSettingsForm.find("#recordingRetentionCheck");
const recordingRetentionDaysField = recordingSettingsForm.find("#recordingRetentionDaysField");
const recordingRetentionDaysInput = recordingSettingsForm.find("#recordingRetentionDaysInput");
const saveRecordingSettingsButton = recordingSettingsForm.find("#saveRecordingSettingsButton");

/** Functions **/

function fillRecordingSettings() {
	const days = SettingsData.recordingRetentionDays || 0;
	recordingRetentionCheck.prop("checked", days > 0);
	recordingRetentionDaysInput.val(days || DefaultRetentionDays);
	recordingRetentionDaysField.prop("hidden", days === 0);
	setFieldError(recordingRetentionDaysInput, null);
	checkRecordingSettingsHasChanges();
}

function checkRecordingSettingsHasChanges() {
	if (SettingsData === null) return { hasChanges: false };
	const result = RecordingSettingsChanges.compare(
		SettingsData,
		{ recordingRetentionDays: () => (recordingRetentionCheck.prop("checked") ? Number(recordingRetentionDaysInput.val()) || null : 0) },
		{ build: true },
	);
	const isEmptyInput = recordingRetentionCheck.prop("checked") && recordingRetentionDaysInput.val() === "";
	saveRecordingSettingsButton.prop("disabled", (!result.hasChanges && !isEmptyInput) || IsSavingSettings);
	return { ...result, hasChanges: result.hasChanges || isEmptyInput };
}

function validateRecordingSettings() {
	const days = recordingRetentionDaysInput[0].valueAsNumber;
	const isValid = !recordingRetentionCheck.prop("checked") || (Number.isInteger(days) && days >= 1 && days <= MaxRetentionDays);
	return setFieldError(recordingRetentionDaysInput, isValid ? null : `Enter a whole number from 1 to ${MaxRetentionDays}.`);
}

async function saveRecordingSettings() {
	if (IsSavingSettings || !checkRecordingSettingsHasChanges().hasChanges) return;
	if (!validateRecordingSettings()) {
		recordingRetentionDaysInput.trigger("focus");
		return;
	}
	const days = recordingRetentionCheck.prop("checked") ? recordingRetentionDaysInput[0].valueAsNumber : 0;
	const savedDays = SettingsData.recordingRetentionDays || 0;
	if (days > 0 && (savedDays === 0 || days < savedDays)) {
		const isConfirmed = await new BootstrapConfirmDialog({
			title: "Delete old recordings?",
			message: `Recordings of all numbers that are older than ${pluralize(days, "day")} are deleted. This cannot be undone.`,
			confirmText: "Save and delete",
			confirmButtonClass: "btn-danger",
		}).show();
		if (!isConfirmed) return;
	}
	if (await saveSettings({ recordingRetentionDays: days }, saveRecordingSettingsButton)) fillRecordingSettings();
	checkRecordingSettingsHasChanges();
}

function bindRecordingSettings() {
	recordingRetentionCheck.on("change", () => recordingRetentionDaysField.prop("hidden", !recordingRetentionCheck.prop("checked")));
	recordingSettingsForm.on("input change", () => {
		checkRecordingSettingsHasChanges();
		if (recordingRetentionDaysInput.hasClass("is-invalid")) validateRecordingSettings();
	});
	recordingSettingsForm.on("submit", (event) => {
		event.preventDefault();
		saveRecordingSettings();
	});
}

/** Init **/

function initRecordingSettingsTab() {
	bindRecordingSettings();
}
