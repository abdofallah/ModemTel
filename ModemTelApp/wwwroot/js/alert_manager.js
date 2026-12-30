class BootstrapAlertManager {
    constructor(containerId = null) {
        this.container = $(`#${containerId || 'BootstrapAlertManager'}`);
        if (this.container.length === 0) {
            this.container = $('<div>', { id: 'BootstrapAlertManager', 'aria-live': 'polite' }).appendTo('body');
        }
    }

    createAlert(options = {}) {
        const {
            type = 'danger',
            message = '',
            resultMessage = '',
            timeout = 0,
            enableDismiss = true
        } = options;

        const alertElement = $('<div>', {
            class: `alert alert-${type} ${enableDismiss ? 'alert-dismissible' : ''} fade`,
            role: type === 'danger' ? 'alert' : 'status'
        });

        this.appendText(alertElement, message);

        if (resultMessage) {
            const resultElement = $('<div>', { class: 'mt-soft mt-small mt-1' });
            this.appendText(resultElement, resultMessage);
            alertElement.append(resultElement);
        }

        if (enableDismiss) {
            const closeButton = $('<button>', { type: 'button', class: 'btn-close', 'aria-label': 'Close' });
            closeButton.on('click', () => this.dismissAlert(alertElement));
            alertElement.append(closeButton);
        }

        this.container.append(alertElement);
        setTimeout(() => alertElement.addClass('show'), 10);

        if (timeout > 0) {
            setTimeout(() => this.dismissAlert(alertElement), timeout + 300);
        }

        return alertElement;
    }

    appendText(element, text) {
        String(text ?? '').split(/\r?\n/).forEach((line, index) => {
            if (index > 0) element.append($('<br>'));
            element.append(document.createTextNode(line));
        });
    }

    dismissAlert(alertElement) {
        alertElement.removeClass('show');
        setTimeout(() => alertElement.remove(), 300);
    }

    clearAllAlerts() {
        this.container.find('.alert').each((index, alert) => this.dismissAlert($(alert)));
    }
}
