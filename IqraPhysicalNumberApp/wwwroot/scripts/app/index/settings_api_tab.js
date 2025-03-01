// API Key Variables
let creatingApiKey = false;

// DOM Elements
const apiKeysTableBody = $('#apiKeysTableBody');
const createApiKeyButton = $('#createApiKeyButton');
const createApiKeyModal = $('#createApiKeyModal');
const apiKeyNameInput = $('#apiKeyName');
const canManagePhoneNumbersCheck = $('#canManagePhoneNumbersCheck');
const canMakeCallsCheck = $('#canMakeCallsCheck');
const canSendSmsCheck = $('#canSendSmsCheck');
const saveApiKeyButton = $('#saveApiKeyButton');
const saveApiKeySpinner = saveApiKeyButton.find('.spinner-border');
const apiKeyCreatedModal = $('#apiKeyCreatedModal');
const newApiKeyValueInput = $('#newApiKeyValue');
const copyApiKeyButton = $('#copyApiKeyButton');

// API Functions
function CreateApiKeyViaAPI(keyData, successCallback, errorCallback) {
    $.ajax({
        url: '/app/api-keys',
        type: 'POST',
        data: JSON.stringify(keyData),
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

function DeleteApiKeyViaAPI(keyId, successCallback, errorCallback) {
    $.ajax({
        url: `/app/api-keys/${keyId}`,
        type: 'DELETE',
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

// UI Functions
function fillApiKeysTable() {
    apiKeysTableBody.empty();

    if (!ApiKeysList || ApiKeysList.length === 0) {
        apiKeysTableBody.append('<tr><td colspan="6" class="text-center">No API keys found</td></tr>');
        return;
    }

    ApiKeysList.forEach(key => {
        const permissionsList = [];
        if (key.canManagePhoneNumbers) permissionsList.push('Manage Phone Numbers');
        if (key.canMakeCalls) permissionsList.push('Make Calls');
        if (key.canSendSms) permissionsList.push('Send SMS');

        const permissions = permissionsList.join(', ') || 'None';
        const createdDate = moment(key.createdAt).format('YYYY-MM-DD HH:mm');
        const lastUsedDate = key.lastUsed === null ? "-" : moment(key.lastUsed).format('YYYY-MM-DD HH:mm');

        const rowHtml = `
            <tr>
                <td>${escapeHtml(key.name)}</td>
                <td><code>${key.key}</code></td>
                <td>${permissions}</td>
                <td>${createdDate}</td>
                <td>${lastUsedDate}</td>
                <td>
                    <button class="btn btn-sm btn-danger" data-key-id="${key.id}" data-key-name="${escapeHtml(key.name)}" key-action="delete">
                        <i class="fa-regular fa-trash"></i>
                    </button>
                </td>
            </tr>
        `;
        apiKeysTableBody.append(rowHtml);
    });
}

function resetApiKeyForm() {
    apiKeyNameInput.val('');
    canManagePhoneNumbersCheck.prop('checked', false);
    canMakeCallsCheck.prop('checked', true);
    canSendSmsCheck.prop('checked', true);
}

// Event Handlers
function setupApiKeyEventHandlers() {
    // Create API Key Button
    createApiKeyButton.on('click', () => {
        resetApiKeyForm();
        createApiKeyModal.modal('show');
    });

    // Save API Key Button
    saveApiKeyButton.on('click', async () => {
        if (creatingApiKey) return;

        const keyName = apiKeyNameInput.val().trim();
        if (!keyName) {
            AlertManager.createAlert({
                type: 'danger',
                message: 'Please enter a name for the API key',
                timeout: 5000
            });
            return;
        }

        creatingApiKey = true;
        saveApiKeyButton.prop('disabled', true);
        saveApiKeySpinner.removeClass('d-none');

        const keyData = {
            name: keyName,
            canManagePhoneNumbers: canManagePhoneNumbersCheck.is(':checked'),
            canMakeCalls: canMakeCallsCheck.is(':checked'),
            canSendSms: canSendSmsCheck.is(':checked')
        };

        try {
            const newKey = await new Promise((resolve, reject) => {
                CreateApiKeyViaAPI(keyData, resolve, reject);
            });

            newApiKeyValueInput.val(newKey.key);

            // Add to local list and refresh table
            newKey.key = newKey.key.substring(0, 4) + '...' + newKey.key.substring(newKey.key.length - 4);
            ApiKeysList.push(newKey);
            fillApiKeysTable();

            // Show the key to the user
            createApiKeyModal.modal('hide');
            apiKeyCreatedModal.modal('show');
        } catch (error) {
            AlertManager.createAlert({
                type: 'danger',
                message: `Failed to create API key: ${error.message || 'Unknown error'}`,
                timeout: 5000
            });
            console.error('Error creating API key:', error);
        } finally {
            creatingApiKey = false;
            saveApiKeyButton.prop('disabled', false);
            saveApiKeySpinner.addClass('d-none');
        }
    });

    // Copy API Key Button
    copyApiKeyButton.on('click', () => {
        newApiKeyValueInput.select();
        document.execCommand('copy');
        AlertManager.createAlert({
            type: 'success',
            message: 'API key copied to clipboard',
            timeout: 3000
        });
    });

    // Delete API Key Button
    apiKeysTableBody.on('click', 'button[key-action="delete"]', function () {
        const keyId = $(this).data('key-id');
        const keyName = $(this).data('key-name');

        if (!keyId) return;

        // Show confirmation dialog
        const confirmDeleteAPIKeyDialog = new BootstrapConfirmDialog({
            title: 'Delete API Key',
            message: `Are you sure you want to delete the API key "${keyName}"? This action cannot be undone.`,
            confirmText: "Delete",
            cancelText: "Cancel",
            confirmButtonClass: "btn-danger",
            zIndex: 2000,
        });

        confirmDeleteAPIKeyDialog.show().then(async (isDeleteConfirmed) => {
            if (!isDeleteConfirmed) {
                return;
            }

            try {
                await new Promise((resolve, reject) => {
                    DeleteApiKeyViaAPI(keyId, resolve, reject);
                });

                // Remove from local list and refresh table
                ApiKeysList = ApiKeysList.filter(k => k.id !== keyId);
                fillApiKeysTable();

                AlertManager.createAlert({
                    type: 'success',
                    message: 'API key deleted successfully',
                    timeout: 5000
                });
            } catch (error) {
                AlertManager.createAlert({
                    type: 'danger',
                    message: `Failed to delete API key: ${error.message || 'Unknown error'}`,
                    timeout: 5000
                });
                console.error('Error deleting API key:', error);
            }
        });
    });
}

// Helper function to escape HTML
function escapeHtml(unsafe) {
    return unsafe
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#039;");
}

// Initialize
function initApiKeysTab() {
    setupApiKeyEventHandlers();

    fillApiKeysTable();
}