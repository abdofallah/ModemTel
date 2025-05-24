// Phone Number Variables
let isEditingPhoneNumber = false;
let currentPhoneNumberId = null;

// DOM Elements
const phoneNumbersTableBody = $('#phoneNumbersTableBody');
const createPhoneNumberButton = $('#createPhoneNumberButton');
const phoneNumberModal = $('#phoneNumberModal');
const phoneNumberModalTitle = $('#phoneNumberModalLabel');
const phoneNumberForm = $('#phoneNumberForm');
const phoneNumberIdInput = $('#phoneNumberId');
const phoneNumberFriendlyNameInput = $('#phoneNumberFriendlyName');
const phoneNumberContryCodeSelect = $('#phoneNumberContryCodeSelect');
const phoneNumberNumberInput = $('#phoneNumberNumberInput');
const phoneNumberIncomingCallWebhookUrlInput = $('#phoneNumberIncomingCallWebhookUrl');
const phoneNumberIncomingSMSWebhookUrlInput = $('#phoneNumberIncomingSMSWebhookUrl');
const phoneNumberActiveCheck = $('#phoneNumberActiveCheck');
const phoneNumberActiveContainer = $('#phoneNumberActiveContainer');
const savePhoneNumberButton = $('#savePhoneNumberButton');
const savePhoneNumberSpinner = savePhoneNumberButton.find('.spinner-border');

// API Functions
function CreatePhoneNumberViaAPI(phoneData, successCallback, errorCallback) {
    $.ajax({
        url: '/app/phone-numbers',
        type: 'POST',
        data: JSON.stringify(phoneData),
        contentType: 'application/json',
        dataType: "json",
        success: (response) => {
            if (!response.success) {
                errorCallback(response);
                return;
            }
            successCallback(response.data);
        },
        error: (error) => {
            errorCallback(error);
        }
    });
}

function UpdatePhoneNumberViaAPI(phoneId, phoneData, successCallback, errorCallback) {
    $.ajax({
        url: `/app/phone-numbers/${phoneId}`,
        type: 'PUT',
        data: JSON.stringify(phoneData),
        contentType: 'application/json',
        dataType: "json",
        success: (response) => {
            if (!response.success) {
                errorCallback(response);
                return;
            }
            successCallback(response.data);
        },
        error: (error) => {
            errorCallback(error);
        }
    });
}

// Global Functions
function updatePhoneNumberModem(phoneId, modemIMEI) {
    const phone = PhoneNumbersList.find(p => p.id === phoneId);
    if (!phone) return;

    phone.modemIMEI = modemIMEI;

    phoneNumbersTableBody.find(`tr[phone-id="${phoneId}"]`).replaceWith(createPhoneNumberTableElement(phone));
}

// UI Functions
function createPhoneNumberTableElement(phone) {
    const formattedNumber = `+${phone.countryCode} ${phone.number}`;
    const statusBadge = phone.isActive
        ? `<span class="badge bg-success">Active</span>`
        : `<span class="badge bg-danger">Inactive</span>`;

    const usageBadge = phone.isInUse
        ? `<span class="badge bg-warning ms-1">In Use</span>`
        : '';

    const modem = ModemsList.find(m => m.imei === phone.modemIMEI);
    const modemName = modem ? (modem.friendlyName || modem.imei) : '-';

    const incomingCallEventWebhookUrl = phone.incomingCallEventWebhookUrl ? truncateMiddle(phone.incomingCallEventWebhookUrl, 30) : '-';
    const incomingSMSEventWebhookUrl = phone.incomingSMSEventWebhookUrl ? truncateMiddle(phone.incomingSMSEventWebhookUrl, 30) : '-';

    const rowHtml = `
            <tr phone-id="${phone.id}">
                <td>${formattedNumber}</td>
                <td>${escapeHtml(phone.friendlyName)}</td>
                <td>${statusBadge}${usageBadge}</td>
                <td>${escapeHtml(modemName)}</td>
                <td><small>${incomingCallEventWebhookUrl}</small></td>
                <td><small>${incomingSMSEventWebhookUrl}</small></td>
                <td>
                    <button class="btn btn-sm btn-info" data-phone-id="${phone.id}" phone-action="edit">
                        <i class="fa-regular fa-edit"></i>
                    </button>
                </td>
            </tr>
        `;

    return rowHtml;
}

function fillPhoneNumbersTable() {
    phoneNumbersTableBody.empty();

    if (!PhoneNumbersList || PhoneNumbersList.length === 0) {
        phoneNumbersTableBody.append('<tr><td colspan="7" class="text-center">No phone numbers found</td></tr>');
        return;
    }

    PhoneNumbersList.forEach(phone => {
        phoneNumbersTableBody.append(createPhoneNumberTableElement(phone));
    });
}

function populateCountryCodeSelect() {
    phoneNumberContryCodeSelect.empty();
    phoneNumberContryCodeSelect.append($(`<option value="" disabled selected>Select Country Code</option>`));

    Object.keys(CountriesList).forEach((countryCode) => {
        const countryData = CountriesList[countryCode];
        phoneNumberContryCodeSelect.append($(`<option value="${countryCode}">${countryData.phone_code} - ${countryData.Country}</option>`));
    });
}

function resetPhoneNumberForm() {
    phoneNumberIdInput.val('');
    phoneNumberFriendlyNameInput.val('');
    phoneNumberIncomingCallWebhookUrlInput.val('');
    phoneNumberIncomingSMSWebhookUrlInput.val('');
    phoneNumberActiveCheck.prop('checked', true);
    phoneNumberContryCodeSelect.val('').change();
    phoneNumberNumberInput.val('');
    currentPhoneNumberId = null;
    isEditingPhoneNumber = false;

    // For new phone numbers, always show modem select
    phoneNumberModalTitle.text('Add Phone Number');

    phoneNumberNumberInput.prop('disabled', false);
    phoneNumberContryCodeSelect.prop('disabled', false);
}

function fillPhoneNumberForm(phoneNumber) {
    phoneNumberIdInput.val(phoneNumber.id);
    phoneNumberFriendlyNameInput.val(phoneNumber.friendlyName);
    phoneNumberIncomingCallWebhookUrlInput.val(phoneNumber.incomingCallEventWebhookUrl);
    phoneNumberIncomingSMSWebhookUrlInput.val(phoneNumber.incomingSMSEventWebhookUrl);
    phoneNumberActiveCheck.prop('checked', phoneNumber.isActive);
    phoneNumberContryCodeSelect.val(phoneNumber.countryCode).change();
    phoneNumberNumberInput.val(phoneNumber.number);
    currentPhoneNumberId = phoneNumber.id;
    isEditingPhoneNumber = true;

    // For editing, hide modem select - can't change modem association
    phoneNumberModalTitle.text('Edit Phone Number');

    phoneNumberNumberInput.prop('disabled', true);
    phoneNumberContryCodeSelect.prop('disabled', true);
}



// Event Handlers
function setupPhoneNumberEventHandlers() {
    // Create Phone Number Button
    createPhoneNumberButton.on('click', () => {
        resetPhoneNumberForm();
        phoneNumberModal.modal('show');
    });

    // Edit Phone Number Button
    phoneNumbersTableBody.on('click', 'button[phone-action="edit"]', function () {
        const phoneId = $(this).data('phone-id');
        const phoneNumber = PhoneNumbersList.find(p => p.id === phoneId);

        if (!phoneNumber) return;

        fillPhoneNumberForm(phoneNumber);
        phoneNumberModal.modal('show');
    });

    // Save Phone Number Button
    savePhoneNumberButton.on('click', async () => {
        if (savePhoneNumberButton.prop('disabled')) return;

        const friendlyName = phoneNumberFriendlyNameInput.val().trim();
        if (!friendlyName) {
            AlertManager.createAlert({
                type: 'danger',
                message: 'Please enter a friendly name',
                timeout: 5000
            });
            return;
        }

        const countryCode = phoneNumberContryCodeSelect.val();
        const number = phoneNumberNumberInput.val().trim();
        if (!countryCode || !number) {
            AlertManager.createAlert({
                type: 'danger',
                message: 'Please enter a valid phone number',
                timeout: 5000
            });
            return;
        }

        savePhoneNumberButton.prop('disabled', true);
        savePhoneNumberSpinner.removeClass('d-none');

        try {
            if (isEditingPhoneNumber) {
                // Update existing phone number
                const updateData = {
                    friendlyName: friendlyName,
                    incomingCallWebhookUrl: phoneNumberIncomingCallWebhookUrlInput.val().trim(),
                    incomingSMSWebhookUrl: phoneNumberIncomingSMSWebhookUrlInput.val().trim(),
                    isActive: phoneNumberActiveCheck.is(':checked')
                };

                const updatedPhone = await new Promise((resolve, reject) => {
                    UpdatePhoneNumberViaAPI(currentPhoneNumberId, updateData, resolve, reject);
                });

                // Update in local list
                const index = PhoneNumbersList.findIndex(p => p.id === currentPhoneNumberId);
                if (index !== -1) {
                    PhoneNumbersList[index] = updatedPhone;
                }

                AlertManager.createAlert({
                    type: 'success',
                    message: 'Phone number updated successfully',
                    timeout: 5000
                });
            } else {
                // Create new phone number
                const createData = {
                    friendlyName: friendlyName,
                    countryCode: countryCode,
                    phoneNumber: number,
                    incomingCallWebhookUrl: phoneNumberIncomingCallWebhookUrlInput.val().trim(),
                    incomingSMSWebhookUrl: phoneNumberIncomingSMSWebhookUrlInput.val().trim()
                };

                const newPhone = await new Promise((resolve, reject) => {
                    CreatePhoneNumberViaAPI(createData, resolve, reject);
                });

                // Add to local list
                PhoneNumbersList.push(newPhone);

                AlertManager.createAlert({
                    type: 'success',
                    message: 'Phone number added successfully',
                    timeout: 5000
                });
            }

            // Refresh table and close modal
            fillPhoneNumbersTable();
            phoneNumberModal.modal('hide');

        } catch (error) {
            AlertManager.createAlert({
                type: 'danger',
                message: `Failed to save phone number: ${error.message || 'Unknown error'}`,
                timeout: 5000
            });
            console.error('Error saving phone number:', error);
        } finally {
            savePhoneNumberButton.prop('disabled', false);
            savePhoneNumberSpinner.addClass('d-none');
        }
    });
}

// Helper Functions
function truncateMiddle(str, maxLength) {
    if (!str || str.length <= maxLength) return str;

    const ellipsis = '...';
    const charsToShow = maxLength - ellipsis.length;
    const frontChars = Math.ceil(charsToShow / 2);
    const backChars = Math.floor(charsToShow / 2);

    return str.substr(0, frontChars) + ellipsis + str.substr(str.length - backChars);
}

function escapeHtml(unsafe) {
    if (!unsafe) return '';
    return unsafe
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#039;");
}

// Initialize
function initPhoneNumbersTab() {
    setupPhoneNumberEventHandlers();

    fillPhoneNumbersTable();
    populateCountryCodeSelect();
}