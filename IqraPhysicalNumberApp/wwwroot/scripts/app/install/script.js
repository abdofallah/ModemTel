// Global
const AlertManager = new BootstrapAlertManager();

// Variables
const installContainer = $('.install-container');
const installForm = installContainer.find("#installForm");

const formFirstName = installForm.find("#firstname");
const formLastName = installForm.find("#lastname");
const formEmail = installForm.find("#email");
const formPassword = installForm.find("#password");
const formConfirmPassword = installForm.find("#confirm-password");

const submitButton = installForm.find("#submitForm");

// Functions

// Init
$(document).ready(() => {
    installForm.on("submit", (event) => {
        event.preventDefault();

        var firstName = formFirstName.val();
        var lastName = formLastName.val();
        var email = formEmail.val();
        var password = formPassword.val();
        var confirmPassword = formConfirmPassword.val();
        var shareTelemetry = $('#shareTelemetry').is(':checked');

        if (firstName.trim() === "" || lastName.trim() === "") {
            AlertManager.createAlert({
                type: "danger",
                message: "First name and last name are required.",
                timeout: 6000,
            });
            return false;
        }

        // validate email
        var emailRegex = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
        if (!emailRegex.test(email)) {
            AlertManager.createAlert({
                type: "danger",
                message: "Invalid email address.",
                timeout: 6000,
            });
            formEmail.addClass('is-invalid');
            return false;
        }

        if (password !== confirmPassword) {
            AlertManager.createAlert({
                type: "danger",
                message: "Passwords do not match.",
                timeout: 6000,
            });
            formPassword.addClass('is-invalid');
            formConfirmPassword.addClass('is-invalid');
            return false;
        }

        const data = {
            firstName: firstName,
            lastName: lastName,
            email: email,
            password: password,
            shareTelemetry: shareTelemetry
        };

        submitButton.prop('disabled', true);

        $.ajax({
            url: '/install',
            method: 'POST',
            data: JSON.stringify(data),
            contentType: 'application/json',
            success: (response) => {
                if (response.success === false) {
                    AlertManager.createAlert({
                        type: "danger",
                        message: "Installation failed. Check console logs for details.",
                        timeout: 3000,
                    });
                    console.error('Installation failed: ', response);

                    submitButton.prop('disabled', false);
                    return;
                }

                AlertManager.createAlert({
                    type: "success",
                    message: "Installation successful. Redirecting to login page.",
                    timeout: 1500,
                });

                setTimeout(() => {
                    window.location.href = '/login';
                }, 1500);
            },
            error: (xhr, status, error) => {
                AlertManager.createAlert({
                    type: "danger",
                    message: "Installation failed. Please try again later.",
                    timeout: 3000,
                });
                console.error('Installation error: ', error);
                submitButton.prop('disabled', false);
            }
        });
    });

    formEmail.on('input', () => {
        formEmail.removeClass('is-invalid');
    });

    formPassword.on('input', () => {
        formPassword.removeClass('is-invalid');
    });

    formConfirmPassword.on('input', () => {
        formConfirmPassword.removeClass('is-invalid');
    });
});