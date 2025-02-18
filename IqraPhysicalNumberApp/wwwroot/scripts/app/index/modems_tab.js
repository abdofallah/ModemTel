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

var RefreshModemTask = null;

var CurrentEditModemIMEI = null;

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

const modemsManagerTab = modemsTab.find("#modemsManagerTab");

// > Details Tab
const modemPortInput = modemsManagerTab.find("#modemPortInput");
const modemIMEIInput = modemsManagerTab.find("#modemIMEIInput");
const modemStateInput = modemsManagerTab.find("#modemStateInput");
const modemSimStateInput = modemsManagerTab.find("#modemSimStateInput");
const modemNetworkProviderInput = modemsManagerTab.find("#modemNetworkProviderInput");
const modemSignalStrengthInput = modemsManagerTab.find("#modemSignalStrengthInput");
const modemInCallInput = modemsManagerTab.find("#modemInCallInput");

/**
 *
 * Functions
 *
 */

/** API Functions **/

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
	const assignedNumber = !modemModelData.assignedNumber || modemModelData.assignedNumber == null || modemModelData.assignedNumber.trim() === "" ? "-" : modemModelData.assignedNumber;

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
                        <button class="btn btn-danger btn-sm ${!modemModelData.state || modemModelData.state == null ? "disabled" : ""}" modem-imei="${modemModelData.imei}" button-type="delete-modem">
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

			showModemsManagerTab();

			fillModemManagerTab(modem);

			CurrentEditModemIMEI = modemImei;
		});

		switchBackToModemsListButton.on("click", (event) => {
			event.preventDefault();

			CurrentEditModemIMEI = null;

			showModemsListTab();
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
