/**
 *
 * Enums
 *
 */

const ModemStateEnum = {
	Unknown: 0,
	Initializing: 1,
	Ready: 2,
	InCall: 3,
	Error: 4,
	Disabled: 5,
};

const ModemSimStateEnum = {
	Unknown: 0,
	Ready: 1,
	NotInserted: 2,
	PinRequired: 3,
	PukRequired: 4,
	Error: 5,
};

/**
 *
 * Dyanmic Variables
 *
 */

let RefreshModemTask = null;

let CurrentEditModemIMEI = null;
let CurrentEditModemConfigurationData = null;

let IsSavingModemConfiguration = false;

let LastLogTimestamp = null;
let ConsoleRefreshTask = null;

let ConsoleSettings = {
	maxLogs: 100,
	initialFrom: 1, // hours
	customDateRange: {
		from: null,
		to: null,
	},
	autoRefresh: true,
};

/**
 *
 * Element Variables
 *
 */

const modemsTab = $("#modems-tab");
const modemTabInnerHeaderContainer = modemsTab.find(".inner-header-container");

// List Tab
const modemsListTab = modemsTab.find("#modemsListTab");
const modemsTableList = modemsListTab.find("#modemsTableList");
const modemListLastUpdatedButton = modemsListTab.find("#modemListLastUpdatedButton");

// Manager Tab
const switchBackToModemsListButton = modemTabInnerHeaderContainer.find("#switchBackToModemsListButton");
const currentModemIdetifierName = modemTabInnerHeaderContainer.find("#currentModemIdetifierName");
const saveModemManagerTabButton = modemTabInnerHeaderContainer.find("#saveModemManagerTabButton");
const saveModemManagerTabButtonSpinner = saveModemManagerTabButton.find(".save-button-spinner");

const modemsManagerTab = modemsTab.find("#modemsManagerTab");

// > Details Tab
const modemPortInput = modemsManagerTab.find("#modemPortInput");
const modemIMEIInput = modemsManagerTab.find("#modemIMEIInput");
const modemStateInput = modemsManagerTab.find("#modemStateInput");
const modemSimStateInput = modemsManagerTab.find("#modemSimStateInput");
const modemNetworkProviderInput = modemsManagerTab.find("#modemNetworkProviderInput");
const modemSignalStrengthInput = modemsManagerTab.find("#modemSignalStrengthInput");
const modemInCallInput = modemsManagerTab.find("#modemInCallInput");

// > Configuration Tab
const modemFriendlyNameInput = modemsManagerTab.find("#modemFriendlyNameInput");
const modemAssignedNumberCountrySelect = modemsManagerTab.find("#modemAssignedNumberCountrySelect");
const modemAssignedNumberInput = modemsManagerTab.find("#modemAssignedNumberInput");
const modemIsEnabledCheckInput = modemsManagerTab.find("#modemIsEnabledCheckInput");

// > Console Tab
const consoleMaxLogsInput = modemsManagerTab.find("#consoleMaxLogsInput");
const consoleInitialFromSelect = modemsManagerTab.find("#consoleInitialFromSelect");
const consoleCustomFromInput = modemsManagerTab.find("#consoleCustomFromInput");
const consoleCustomToInput = modemsManagerTab.find("#consoleCustomToInput");
const consoleAutoRefreshCheck = modemsManagerTab.find("#consoleAutoRefreshCheck");
const consoleRefreshButton = modemsManagerTab.find("#consoleRefreshButton");
const customDateRangeContainer = modemsManagerTab.find(".custom-date-range");

const modemConsoleOutput = modemsManagerTab.find("#modemConsoleOutput");
const modemCommandInput = modemsManagerTab.find("#commandInput");
const modemCommandTypeSelect = modemsManagerTab.find("#commandTypeSelect");
const modemSendCommandButton = modemsManagerTab.find("#sendCommandButton");
const modemEndCallButton = modemsManagerTab.find("#modemEndCallButton");
const modemCancelUssdButton = modemsManagerTab.find("#modemCancelUssdButton");

/**
 *
 * Functions
 *
 */

/** API Functions **/
function SaveModemConfigurationToAPI(formData, successCallback, errorCallback) {
	$.ajax({
		url: `/app/modems/${CurrentEditModemIMEI}/configuration/save`,
		type: "POST",
		data: formData,
		contentType: "application/json",
		success: (response) => {
			if (!response.success) {
				errorCallback(response);
				return;
			}

			successCallback(response.data);
		},
		error: (error) => {
			errorCallback(error);
		},
	});
}

/** Functions **/
function fillModemsListTab() {
	modemsTableList.empty();

	if (ModemsList.length === 0) {
		modemsTableList.append('<tr><td colspan="5">No modems found.</td></tr>');
	} else {
		for (const modemModelData of ModemsList) {
			modemsTableList.append($(createModemTableListElement(modemModelData)));
		}
	}
}

function createModemTableListElement(modemModelData) {
	let connectedStatusElement = "";
	if (!modemModelData.state || modemModelData.state == null) {
		connectedStatusElement = `<span class="badge m-1 bg-danger">Modem Disconnected</span>`;
	} else if (modemModelData.state === ModemStateEnum.Initializing) {
		connectedStatusElement = `<span class="badge m-1 bg-information">Modem Initalizing</span>`;
	} else if (modemModelData.state === ModemStateEnum.Ready || modemModelData.state === ModemStateEnum.InCall) {
		connectedStatusElement = `<span class="badge m-1 bg-success">Modem Ready</span>`;
	} else {
		connectedStatusElement = `<span class="badge m-1 bg-warning">Modem Error</span>`;
	}

	let simStateElement = "";
	if (!modemModelData.simState || modemModelData.simState == null) {
		simStateElement = "";
	} else if (modemModelData.simState === ModemSimStateEnum.Ready) {
		simStateElement = `<span class="badge m-1 bg-success">Sim Ready</span>`;
	} else if (modemModelData.simState === ModemSimStateEnum.NotInserted) {
		simStateElement = `<span class="badge m-1 bg-warning">Sim not inserted</span>`;
	} else if (modemModelData.simState === ModemSimStateEnum.PinRequired || modemModelData.simState === ModemSimStateEnum.PukRequired) {
		simStateElement = `<span class="badge m-1 bg-warning">Sim requires PIN or PUK</span>`;
	} else {
		simStateElement = `<span class="badge m-1 bg-danger">Sim Error</span>`;
	}

	let networkOperatorAndStrength = "";
	if (
		modemModelData.state &&
		modemModelData.state != null &&
		(modemModelData.state === ModemStateEnum.Ready || modemModelData.state === ModemStateEnum.InCall) &&
		modemModelData.simState &&
		modemModelData.simState != null &&
		(modemModelData.simState === ModemSimStateEnum.Ready || modemModelData.simState === ModemSimStateEnum.PinRequired || modemModelData.simState === ModemSimStateEnum.PukRequired)
	) {
		if (!modemModelData.operatorName || modemModelData.operatorName == null || modemModelData.operatorName.trim() === "") {
			networkOperatorAndStrength = "<span class='badge m-1 bg-warning'>No Network</span>";
		} else {
			if (!modemModelData.signalStrength || modemModelData.signalStrength == null || modemModelData.signalStrength === 0) {
				networkOperatorAndStrength = `<span class="badge m-1 bg-warning">${removeRepeatedWords(modemModelData.operatorName)} - Bad Signal</span>`;
			} else {
				networkOperatorAndStrength = `<span class="badge m-1 bg-success"> ${removeRepeatedWords(modemModelData.operatorName)}<br>${modemModelData.signalStrength}/100 Signal </span>`;
			}
		}
	}

	const friendlyName = !modemModelData.friendlyName || modemModelData.friendlyName == null || modemModelData.friendlyName.trim() === "" ? "-" : modemModelData.friendlyName;

	let assignedNumber = "-";
	if (
		modemModelData.assignedNumber.number || modemModelData.assignedNumber.number != null || modemModelData.assignedNumber.number.trim() !== ""
		&&
		modemModelData.assignedNumber.countryCode || modemModelData.assignedNumber.countryCode != null || modemModelData.assignedNumber.countryCode.trim() !== ""
	)
	{
		const countryData = CountriesList[modemModelData.assignedNumber.countryCode];

		assignedNumber = countryData ? `(${modemModelData.assignedNumber.countryCode}) ${countryData.phone_code} ${modemModelData.assignedNumber.number}` : "-";
	}

	return `
                <tr>
                    <td>
                        ${connectedStatusElement}${simStateElement}${networkOperatorAndStrength}
                    </td>
                    <td>${modemModelData.imei}</td>
                    <td>${friendlyName}</td>
                    <td>${assignedNumber}</td>
                    <td>
                        <button class="btn btn-info btn-sm" modem-imei="${modemModelData.imei}" button-type="view-modem">
                            <i class="fa-regular fa-eye"></i>
                        </button>
                        <button class="btn btn-danger btn-sm ${modemModelData.state === ModemStateEnum.Unknown ? "" : "disabled"}" modem-imei="${modemModelData.imei}" button-type="delete-modem">
                            <i class="fa-regular fa-trash"></i>
                        </button>
                    </td>
                </tr>
            `;
}

function showModemsManagerTab() {
	modemsListTab.removeClass("show");
	setTimeout(() => {
		modemsListTab.addClass("d-none");

		modemsManagerTab.removeClass("d-none");
		modemTabInnerHeaderContainer.removeClass("d-none");
		setTimeout(() => {
			modemsManagerTab.addClass("show");
			modemTabInnerHeaderContainer.addClass("show");
			setDynamicBodyHeight();
		}, 10);
	}, 300);
}

function showModemsListTab() {
	modemsManagerTab.removeClass("show");
	modemTabInnerHeaderContainer.removeClass("show");
	setTimeout(() => {
		modemsManagerTab.addClass("d-none");
		modemTabInnerHeaderContainer.addClass("d-none");

		modemsListTab.removeClass("d-none");
		setTimeout(() => {
			modemsListTab.addClass("show");

			setDynamicBodyHeight();
		}, 10);
	}, 300);
}

function fillInitialModemsManagerTab() {
	modemAssignedNumberCountrySelect.append($(`<option value="" disabled selected>Select Country Code</option>`));
	Object.keys(CountriesList).forEach((countryCode) => {
		const countryData = CountriesList[countryCode];
		modemAssignedNumberCountrySelect.append($(`<option value="${countryCode}">${countryData.phone_code} - ${countryData.Country}</option>`));
	});
}

function fillModemManagerTab(modemData) {
	let identifierNameNav = modemData.imei;
	if (modemData.friendlyName && modemData.friendlyName != null && modemData.friendlyName.trim() !== "") {
		identifierNameNav = `${modemData.friendlyName} (${modemData.imei})`;
	}

	currentModemIdetifierName.text(identifierNameNav);

	fillModemManagerDetailsTab(modemData);
	fillModemManagerConfigurationTab(modemData);
}
function fillModemManagerDetailsTab(modemData) {
	if (!modemData.portId || modemData.portId == null || modemData.portId.trim() === "") {
		modemPortInput.val("NOT CONNECTED");
	} else {
		modemPortInput.val(modemData.portId);
	}

	modemIMEIInput.val(modemData.imei);

	if (!modemData.state || modemData.state == null) {
		modemStateInput.val("DISCONNECTED");
	} else if (modemData.state === ModemStateEnum.Ready || modemData.state === ModemStateEnum.InCall) {
		modemStateInput.val("CONNECTED");
	} else if (modemData.state === ModemStateEnum.Initializing) {
		modemStateInput.val("INITIALIZING");
	} else {
		modemStateInput.val("ERROR");
	}

	if (!modemData.simState || modemData.simState == null) {
		modemSimStateInput.val("UNKNOWN");
	} else if (modemData.simState === ModemSimStateEnum.Ready) {
		modemSimStateInput.val("READY");
	} else if (modemData.simState === ModemSimStateEnum.NotInserted) {
		modemSimStateInput.val("NOT INSERTED");
	} else if (modemData.simState === ModemSimStateEnum.PinRequired) {
		modemSimStateInput.val("PIN REQUIRED");
	} else if (modemData.simState === ModemSimStateEnum.PukRequired) {
		modemSimStateInput.val("PUK REQUIRED");
	} else {
		modemSimStateInput.val("ERROR");
	}

	if (!modemData.operatorName || modemData.operatorName == null) {
		modemNetworkProviderInput.val("-");
	} else {
		modemNetworkProviderInput.val(modemData.operatorName);
	}

	if (!modemData.signalStrength || modemData.signalStrength == null || modemData.signalStrength === 0) {
		modemSignalStrengthInput.val("-");
	} else {
		modemSignalStrengthInput.val(modemData.signalStrength);
	}

	if (!modemData.inCall || modemData.inCall == null) {
		modemInCallInput.val("NO");
	} else if (modemData.inCall) {
		modemInCallInput.val("YES");
	}
}
function fillModemManagerConfigurationTab(modemData) {
	modemFriendlyNameInput.val(modemData.friendlyName);
	modemAssignedNumberCountrySelect.val(modemData.assignedNumber.countryCode).change();
	modemAssignedNumberInput.val(modemData.assignedNumber.number);
	modemIsEnabledCheckInput.prop("checked", modemData.isEnabled);
}

function checkModemManagerConfigurationTabHasChanges(enableDisableButton = true) {
	if (CurrentEditModemIMEI == null) return;

	let hasChanges = false;
	const changes = {
		friendlyName: modemFriendlyNameInput.val(),
		assignedNumber: {
			countryCode: modemAssignedNumberCountrySelect.find("option:selected").val(),
			number: modemAssignedNumberInput.val(),
		},
		isEnabled: modemIsEnabledCheckInput.prop("checked"),
	};

	if (changes.friendlyName !== CurrentEditModemConfigurationData.friendlyName) {
		hasChanges = true;
	}
	if (changes.assignedNumber.countryCode !== CurrentEditModemConfigurationData.assignedNumber.countryCode) {
		hasChanges = true;
	}
	if (changes.assignedNumber.number !== CurrentEditModemConfigurationData.assignedNumber.number) {
		hasChanges = true;
	}
	if (changes.isEnabled !== CurrentEditModemConfigurationData.isEnabled) {
		hasChanges = true;
	}

	if (enableDisableButton) {
		saveModemManagerTabButton.prop("disabled", !hasChanges);
	}

	return { hasChanges, changes };
}

function validateModemManagerConfigurationTab(onlyRemove = true) {
	const errors = [];
	let validated = true;

	const friendlyName = modemFriendlyNameInput.val();
	if (!friendlyName || friendlyName == null || friendlyName.trim() === "") {
		validated = false;
		errors.push("Friendly name is required.");
		if (!onlyRemove) {
			modemFriendlyNameInput.addClass("is-invalid");
		}
	} else {
		modemFriendlyNameInput.removeClass("is-invalid");
	}

	const assignedNumberCountryCode = modemAssignedNumberCountrySelect.find("option:selected").val();
	const isCountryCodeSelected = assignedNumberCountryCode && assignedNumberCountryCode != null && assignedNumberCountryCode.trim() !== "";

	const assignedNumber = modemAssignedNumberInput.val();
	const isNumberAssigned = assignedNumber && assignedNumber != null && assignedNumber.trim() !== "";

	if (isCountryCodeSelected || isNumberAssigned) {
		if (!isCountryCodeSelected) {
			validated = false;
			errors.push("Country code is required.");
			if (!onlyRemove) {
				modemAssignedNumberCountrySelect.addClass("is-invalid");
			}
		}

		if (!isNumberAssigned) {
			validated = false;
			errors.push("Number is required.");
			if (!onlyRemove) {
				modemAssignedNumberInput.addClass("is-invalid");
			}
		}
	} else {
		modemAssignedNumberCountrySelect.removeClass("is-invalid");
		modemAssignedNumberInput.removeClass("is-invalid");
	}

	return {
		validated: validated,
		errors: errors,
	};
}

function resetAndClearModemManagerTab() {
	modemFriendlyNameInput.val("");
	modemAssignedNumberCountrySelect.val("").change();
	modemAssignedNumberInput.val("");
	modemIsEnabledCheckInput.prop("checked", false);

	saveModemManagerTabButton.prop("disabled", true);

	$("#modems-manager-details-tab").click();
}

function startConsoleRefresh() {
	if (ConsoleRefreshTask !== null || !ConsoleSettings.autoRefresh) return;

	ConsoleRefreshTask = setInterval(() => {
		loadModemLogs();
	}, 1000);
}

function stopConsoleRefresh() {
	if (ConsoleRefreshTask === null) return;

	clearInterval(ConsoleRefreshTask);
	ConsoleRefreshTask = null;
}

function loadModemLogs() {
	if (!CurrentEditModemIMEI) return;

	const uploadData = {
		maxLogs: ConsoleSettings.maxLogs,
	};

	if (LastLogTimestamp && !ConsoleSettings.customDateRange.from) {
		uploadData.since = LastLogTimestamp.toISOString();
	} else if (ConsoleSettings.customDateRange.from) {
		uploadData.since = ConsoleSettings.customDateRange.from.toISOString();

		if (ConsoleSettings.customDateRange.to) {
			uploadData.until = ConsoleSettings.customDateRange.to.toISOString();
		}
	} else {
		// Default initial from setting
		uploadData.since = moment().subtract(ConsoleSettings.initialFrom, "hours").toISOString();
	}

	$.ajax({
		url: `/app/modems/${CurrentEditModemIMEI}/logs`,
		type: "POST",
		data: JSON.stringify(uploadData),
		contentType: "application/json",
		success: (response) => {
			if (!response.success) {
				AlertManager.createAlert({
					type: "danger",
					message: `Failed to load logs: ${response.message}`,
					timeout: 6000,
				});
				return;
			}

			if (response.data.length > 0) {
				// Clear console if it's a new search (not an update)
				if (LastLogTimestamp === null || ConsoleSettings.customDateRange.from) {
					modemConsoleOutput.empty();
				}

				response.data.forEach((log) => {
					addLogEntry(log);
				});

				// Only update LastLogTimestamp if we're not in custom date range mode
				if (!ConsoleSettings.customDateRange.from) {
					LastLogTimestamp = new Date(response.data[response.data.length - 1].timestamp);
				}

				// Scroll to bottom
				modemConsoleOutput.scrollTop(modemConsoleOutput[0].scrollHeight);
			}
		},
		error: (error) => {
			AlertManager.createAlert({
				type: "danger",
				message: "Error occurred while loading logs. Check console logs for details.",
				timeout: 6000,
			});
			console.error("Error loading logs:", error);
		},
	});
}

function addLogEntry(log) {
	const timestamp = moment(log.timestamp).format("YYYY-MM-DD HH:mm:ss.SSS");
	const typeClass = `log-type-${log.type.toLowerCase()}`;

	let messageContent = log.message;
	if (log.relatedCommand) {
		messageContent = `[${log.relatedCommand}] ${messageContent}`;
	}

	const logHtml = `
        <div class="log-entry ${typeClass}">
            <span class="log-timestamp">[${timestamp}]</span>
            <span class="log-message">${messageContent}</span>
        </div>
    `;

	modemConsoleOutput.append(logHtml);
}

// Helpers
function removeRepeatedWords(str) {
	const words = str.split(/\s+/);
	const uniqueWords = [...new Set(words)];
	return uniqueWords.join(" ");
}

/**
 *
 * INIT
 *
 */

function initModemsTab() {
	$(document).ready(() => {
		/** Event Handlers **/
		modemsTableList.on("click", "button[button-type='view-modem']", (event) => {
			event.preventDefault();
			event.stopPropagation();

			const currentElement = $(event.currentTarget);
			const modemImei = currentElement.attr("modem-imei");

			let modem = ModemsList.find((modem) => modem.imei === modemImei);
			if (modem && modem != null) {
				modem = { ...modem };
			} else {
				AlertManager.createAlert({
					type: "danger",
					message: "Modem not found.",
					timeout: 6000,
				});
				return;
			}

			resetAndClearModemManagerTab();

			CurrentEditModemConfigurationData = {
				assignedNumber: modem.assignedNumber,
				friendlyName: modem.friendlyName,
				isEnabled: modem.isEnabled,
			};

			showModemsManagerTab();

			fillModemManagerTab(modem);

			CurrentEditModemIMEI = modemImei;
		});

		switchBackToModemsListButton.on("click", (event) => {
			event.preventDefault();

			CurrentEditModemIMEI = null;
			LastLogTimestamp = null;
			CurrentEditModemConfigurationData = null;

			showModemsListTab();
		});

		function initModemManagerConfigurationFieldsHandlers() {
			modemFriendlyNameInput.on("input", (event) => {
				checkModemManagerConfigurationTabHasChanges();
			});

			modemAssignedNumberCountrySelect.on("change", (event) => {
				checkModemManagerConfigurationTabHasChanges();
			});

			modemAssignedNumberInput.on("input", (event) => {
				checkModemManagerConfigurationTabHasChanges();
			});

			modemIsEnabledCheckInput.on("change", (event) => {
				checkModemManagerConfigurationTabHasChanges();
			});
		}
		initModemManagerConfigurationFieldsHandlers();

		function initModemManagerConsoleHandlers() {
			// Max logs handler
			consoleMaxLogsInput.on("change", (event) => {
				ConsoleSettings.maxLogs = parseInt(event.target.value);
				LastLogTimestamp = null;
				loadModemLogs();
			});

			// Initial from handler
			consoleInitialFromSelect.on("change", (event) => {
				const value = event.target.value;
				if (value === "custom") {
					customDateRangeContainer.removeClass("d-none");
					const now = moment();
					consoleCustomToInput.val(now.format("YYYY-MM-DDTHH:mm"));
					consoleCustomFromInput.val(now.subtract(1, "hour").format("YYYY-MM-DDTHH:mm"));
				} else {
					customDateRangeContainer.addClass("d-none");
					ConsoleSettings.initialFrom = parseInt(value);
					ConsoleSettings.customDateRange = { from: null, to: null };
				}
				LastLogTimestamp = null;
				loadModemLogs();
			});

			// Custom date range handlers
			consoleCustomFromInput.on("change", (event) => {
				ConsoleSettings.customDateRange.from = moment(event.target.value).toDate();
				LastLogTimestamp = null;
				loadModemLogs();
			});

			consoleCustomToInput.on("change", (event) => {
				ConsoleSettings.customDateRange.to = moment(event.target.value).toDate();
				LastLogTimestamp = null;
				loadModemLogs();
			});

			// Auto refresh handler
			consoleAutoRefreshCheck.on("change", (event) => {
				ConsoleSettings.autoRefresh = event.target.checked;
				if (ConsoleSettings.autoRefresh) {
					startConsoleRefresh();
				} else {
					stopConsoleRefresh();
				}
			});

			// Manual refresh handler
			consoleRefreshButton.on("click", (event) => {
				event.preventDefault();
				loadModemLogs();
			});

			// Command input handlers
			modemCommandInput.on("keypress", (event) => {
				if (event.key === "Enter") {
					event.preventDefault();
					modemSendCommandButton.click();
				}
			});

			modemSendCommandButton.on("click", (event) => {
				event.preventDefault();

				const command = modemCommandInput.val().trim();
				if (!command) return;

				const commandType = modemCommandTypeSelect.val();

				const uploadData = {
					type: commandType,
					command: command,
				};

				$.ajax({
					url: `/app/modems/${CurrentEditModemIMEI}/command/send`,
					type: "POST",
					data: JSON.stringify(uploadData),
					contentType: "application/json",
					success: (response) => {
						if (!response.success) {
							AlertManager.createAlert({
								type: "danger",
								message: `Failed to send command: ${response.message}`,
								timeout: 6000,
							});
							return;
						}

						modemCommandInput.val("");
					},
					error: (error) => {
						AlertManager.createAlert({
							type: "danger",
							message: "Error occurred while sending command. Check console logs for details.",
							timeout: 6000,
						});
						console.error("Error sending command:", error);
					},
				});
			});

			modemEndCallButton.on("click", (event) => {
				event.preventDefault();

				modemEndCallButton.prop("disabled", true);

				$.ajax({
					url: `/app/modems/${CurrentEditModemIMEI}/command/endcall`,
					type: "POST",
					contentType: "application/json",
					success: (response) => {
						if (!response.success) {
							AlertManager.createAlert({
								type: "danger",
								message: `Failed to end call: ${response.message}`,
								timeout: 6000,
							});
							return;
						}
					},
					error: (error) => {
						AlertManager.createAlert({
							type: "danger",
							message: "Error occurred while ending call. Check console logs for details.",
							timeout: 6000,
						});
						console.error("Error ending call:", error);
					},
				});
			});

			modemCancelUssdButton.on("click", (event) => {
				event.preventDefault();

				modemCancelUssdButton.prop("disabled", true);

				$.ajax({
					url: `/app/modems/${CurrentEditModemIMEI}/command/cancelussd`,
					type: "POST",
					contentType: "application/json",
					success: (response) => {
						if (!response.success) {
							AlertManager.createAlert({
								type: "danger",
								message: `Failed to cancel USSD session: ${response.message}`,
								timeout: 6000,
							});
							return;
						}
					},
					error: (error) => {
						AlertManager.createAlert({
							type: "danger",
							message: "Error occurred while canceling USSD session. Check console logs for details.",
							timeout: 6000,
						});
						console.error("Error canceling USSD session:", error);
					},
				});
			});

			// Tab change handler
			$("#modems-manager-console-tab").on("shown.bs.tab", () => {
				LastLogTimestamp = null;
				loadModemLogs();
				startConsoleRefresh();
			});

			$("#modems-manager-console-tab").on("hidden.bs.tab", () => {
				stopConsoleRefresh();
			});
		}
		initModemManagerConsoleHandlers();

		saveModemManagerTabButton.on("click", (event) => {
			event.preventDefault();

			const validation = validateModemManagerConfigurationTab(false);
			if (!validation.validated) {
				AlertManager.createAlert({
					type: "danger",
					message: `Validation failed. Please check the fields and try again:<br><br>${validation.errors.join("<br>")}`,
					timeout: 6000,
				});
				return;
			}

			const changes = checkModemManagerConfigurationTabHasChanges(false);
			if (!changes.hasChanges) {
				return;
			}

			saveModemManagerTabButton.prop("disabled", true);
			saveModemManagerTabButtonSpinner.removeClass("d-none");

			IsSavingModemConfiguration = true;

			SaveModemConfigurationToAPI(
				JSON.stringify(changes.changes),
				(response) => {
					let identifierNameNav = CurrentEditModemIMEI;
					if (changes.changes.friendlyName && changes.changes.friendlyName != null && changes.changes.friendlyName.trim() !== "") {
						identifierNameNav = `${changes.changes.friendlyName} (${CurrentEditModemIMEI})`;
					}
					currentModemIdetifierName.text(identifierNameNav);

					CurrentEditModemConfigurationData = changes.changes;

					AlertManager.createAlert({
						type: "success",
						message: "Modem configuration saved successfully.",
						enableDismiss: false,
					});

					saveModemManagerTabButton.prop("disabled", true);
					saveModemManagerTabButtonSpinner.addClass("d-none");

					IsSavingModemConfiguration = false;
				},
				(responseError) => {
					AlertManager.createAlert({
						type: "danger",
						message: "Error occured while saving modem configuration. Check console logs for details.",
						enableDismiss: false,
					});
					console.error("Error occured while saving modem configuration: ", responseError);

					saveModemManagerTabButton.prop("disabled", false);
					saveModemManagerTabButtonSpinner.addClass("d-none");

					IsSavingModemConfiguration = false;
				},
			);
		});

		// Init
		fillModemsListTab();
		fillInitialModemsManagerTab();
		setTimeout(() => {
			RefreshModemTask = setInterval(() => {
				FetchModemsFromAPI(
					(modemsResult) => {
						ModemsList = modemsResult;

						fillModemsListTab();

						modemListLastUpdatedButton.html(`Refreshed: ${moment().format("HH:mm:ss")}`);

						if (CurrentEditModemIMEI !== null) {
							let modem = ModemsList.find((modem) => modem.imei === CurrentEditModemIMEI);
							if (modem && modem != null) {
								modem = { ...modem };
							}

							fillModemManagerDetailsTab(modem);

							modemEndCallButton.prop("disabled", !modem.isInCall);
							modemCancelUssdButton.prop("disabled", !modem.isUSSDSessionActive);
						}
					},
					(modemsResultError) => {
						AlertManager.createAlert({
							type: "danger",
							message: "Error occured while fetching modems list. Automatic refresh has been disabled.<br><br>Check browser console for logs.",
							enableDismiss: false,
						});

						console.error(`Error occured while fetching modems list: ${modemsResultError}`);

						clearInterval(RefreshModemTask);
					},
				);
			}, 1000);
		}, 2000);
	});
}
