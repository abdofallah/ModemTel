/**
 *
 * Enums
 *
 */

const ModemStateEnum = {
	Unknown: 0,
	Initializing: 1,
	Ready: 2,
	Error: 3,
	Disabled: 4,
};

const ModemSimStateEnum = {
	Unknown: 0,
	Initializing: 1,
	Ready: 2,
	NotInserted: 3,
	PinRequired: 4,
	PukRequired: 5,
	Error: 6,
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
let isFetchingLogs = false;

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
const modemAssignedNumberSelect = modemsManagerTab.find("#modemAssignedNumberSelect");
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
	if (modemModelData.assignedPhoneNumberId !== null)
	{
		const phoneNumberData = PhoneNumbersList.find((phoneNumber) => phoneNumber.id === modemModelData.assignedPhoneNumberId);
		if (phoneNumberData && phoneNumberData !== null) {
			const countryData = CountriesList[phoneNumberData.countryCode];

			if (countryData && countryData !== null) {
				assignedNumber = `(${phoneNumberData.countryCode}) ${countryData.phone_code} ${phoneNumberData.number}`;
			}
		}	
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
	modemAssignedNumberSelect.val(modemData.assignedPhoneNumberId == null ? "" : modemData.assignedPhoneNumberId).change();	
	modemIsEnabledCheckInput.prop("checked", modemData.isEnabled);
}

function checkModemManagerConfigurationTabHasChanges(enableDisableButton = true) {
	if (CurrentEditModemIMEI == null) return;

	let hasChanges = false;
	const changes = {
		friendlyName: modemFriendlyNameInput.val(),
		assignedPhoneNumberId: null,
		isEnabled: modemIsEnabledCheckInput.prop("checked"),
	};

	let phoneNumberId = modemAssignedNumberSelect.find("option:selected").val();
	changes.assignedPhoneNumberId = phoneNumberId === "" ? null : phoneNumberId;

	if (changes.friendlyName !== CurrentEditModemConfigurationData.friendlyName) {
		hasChanges = true;
	}
	if (changes.assignedPhoneNumberId !== CurrentEditModemConfigurationData.assignedPhoneNumberId) {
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

	return {
		validated: validated,
		errors: errors,
	};
}

function resetAndClearModemManagerTab() {
	modemFriendlyNameInput.val("");

	modemAssignedNumberSelect.empty();
	modemAssignedNumberSelect.append(`<option value="" selected>None</option>`);
	PhoneNumbersList.forEach((phoneNumberData) => {
		const countryCodeData = CountriesList[phoneNumberData.countryCode];
		modemAssignedNumberSelect.append(`<option value="${phoneNumberData.id}">${phoneNumberData.friendlyName} - ${countryCodeData.phone_code} ${phoneNumberData.number}</option >`);
	});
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
	isFetchingLogs = false;
}

function loadModemLogs() {
	if (!CurrentEditModemIMEI) return;
	if (isFetchingLogs) return;
	isFetchingLogs = true;

	const uploadData = {
		maxLogs: ConsoleSettings.maxLogs,
	};

	// Determine 'since' and 'until' based on settings
	let isNewSearch = false;
	if (LastLogTimestamp) {
		uploadData.since = LastLogTimestamp.toISOString();
	}
	//else if (ConsoleSettings.customDateRange.from) {
	//	isNewSearch = true; // Custom range always implies a new search
	//	uploadData.since = ConsoleSettings.customDateRange.from.toISOString();
	//	if (ConsoleSettings.customDateRange.to) {
	//		uploadData.until = ConsoleSettings.customDateRange.to.toISOString();
	//	}
	//}
	else {
		isNewSearch = true; // First load or initial range implies a new search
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
				stopConsoleRefresh();
				return;
			}

			if (response.data.length > 0) {
				if (isNewSearch) {
					modemConsoleOutput.empty();
					response.data = response.data.reverse();
				}

				let addedCount = 0;
				response.data.forEach((log) => {
					const logId = `log-${log.id}`;
					if (modemConsoleOutput.find(`#${logId}`).length === 0) {
						addLogEntry(log, logId);
						addedCount++;
					}
				});

				// Only update LastLogTimestamp if we're not in custom date range mode
				if (response.data.length > 0) {
					if (LastLogTimestamp || LastLogTimestamp != null) {
						LastLogTimestamp = new Date(response.data[0].timestamp);				
					}
					else {
						LastLogTimestamp = new Date(response.data[response.data.length - 1].timestamp);
					}
				}

				// Scroll to bottom
				if (addedCount > 0) {
					modemConsoleOutput.scrollTop(modemConsoleOutput[0].scrollHeight);
				}
			}
		},
		error: (error) => {
			AlertManager.createAlert({
				type: "danger",
				message: "Error occurred while loading logs. Auto-refresh logs disabled. Check console logs for details.",
				timeout: 6000,
			});
			console.error("Error loading logs:", error);
			stopConsoleRefresh();
			return;
		},
		complete: () => {
            isFetchingLogs = false;
		}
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

	const maxEntries = ConsoleSettings.maxLogs;
	const currentEntries = modemConsoleOutput.children('.log-entry');
	if (currentEntries.length > maxEntries) {
		currentEntries.slice(0, currentEntries.length - maxEntries).remove();
	}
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
				assignedPhoneNumberId: modem.assignedPhoneNumberId,
				friendlyName: modem.friendlyName,
				isEnabled: modem.isEnabled,
			};

			CurrentEditModemIMEI = modemImei;

			showModemsManagerTab();

			fillModemManagerTab(modem);
		});

		switchBackToModemsListButton.on("click", (event) => {
			event.preventDefault();

			stopConsoleRefresh();
			CurrentEditModemIMEI = null;
			LastLogTimestamp = null;
			CurrentEditModemConfigurationData = null;
			isFetchingLogs = false;

			showModemsListTab();
		});

		function initModemManagerConfigurationFieldsHandlers() {
			modemFriendlyNameInput.on("input", (event) => {
				checkModemManagerConfigurationTabHasChanges();
			});

			modemAssignedNumberSelect.on("change", (event) => {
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
				modemConsoleOutput.empty();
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
				modemConsoleOutput.empty();
				loadModemLogs();
			});

			// Custom date range handlers
			consoleCustomFromInput.on("change", (event) => {
				ConsoleSettings.customDateRange.from = moment(event.target.value).toDate();
				LastLogTimestamp = null;
				modemConsoleOutput.empty();
				loadModemLogs();
			});

			consoleCustomToInput.on("change", (event) => {
				ConsoleSettings.customDateRange.to = moment(event.target.value).toDate();
				LastLogTimestamp = null;
				modemConsoleOutput.empty();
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
				LastLogTimestamp = null;
				modemConsoleOutput.empty();
				loadModemLogs();
				if (ConsoleSettings.autoRefresh) {
					startConsoleRefresh();
				}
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

					if (CurrentEditModemConfigurationData.assignedPhoneNumberId) {
						updatePhoneNumberModem(CurrentEditModemConfigurationData.assignedPhoneNumberId, null);
					}

					CurrentEditModemConfigurationData = changes.changes;

					if (CurrentEditModemConfigurationData.assignedPhoneNumberId) {
						updatePhoneNumberModem(CurrentEditModemConfigurationData.assignedPhoneNumberId, CurrentEditModemIMEI);
					}

					AlertManager.createAlert({
						type: "success",
						message: "Modem configuration saved successfully.",
						timeout: 5000
					});

					saveModemManagerTabButton.prop("disabled", true);
					saveModemManagerTabButtonSpinner.addClass("d-none");

					IsSavingModemConfiguration = false;
				},
				(responseError) => {
					AlertManager.createAlert({
						type: "danger",
						message: "Error occured while saving modem configuration. Check console logs for details.",
						timeout: 5000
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
