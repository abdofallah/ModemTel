// Global
const AlertManager = new BootstrapAlertManager();

// Variables
const loginContainer = $('.login-container');
const loginForm = loginContainer.find("#loginForm");

const formEmail = loginForm.find("#email");
const formPassword = loginForm.find("#password");
const submitButton = loginForm.find("button[type='submit']");

// Functions
function setCookie(name, value, hours) {
    var expires = '';
    if (hours) {
        var date = new Date();
        date.setTime(date.getTime() + (hours * 60 * 60 * 1000));
        expires = '; expires=' + date.toUTCString();
    }
    document.cookie = name + '=' + (value || '') + expires + '; path=/';
}

// Init
$(document).ready(() => {
    loginForm.on("submit", (event) => {
        event.preventDefault();

        var email = formEmail.val();
        var password = formPassword.val();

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

        if (password.trim() === "") {
            AlertManager.createAlert({
                type: "danger",
                message: "Password is required.",
                timeout: 6000,
            });
            formPassword.addClass('is-invalid');
            return false;
        }

        const loginData = {
            email: email,
            password: password
        };

        submitButton.prop('disabled', true);

        $.ajax({
            url: '/auth/login',
            method: 'POST',
            data: JSON.stringify(loginData),
            contentType: 'application/json',
            success: (response) => {
                if (response.success === false) {
                    AlertManager.createAlert({
                        type: "danger",
                        message: "Login failed. Please check your credentials.",
                        timeout: 3000,
                    });
                    console.error('Login failed: ', response);

                    submitButton.prop('disabled', false);
                    return;
                }

                // set cookies
                setCookie('sessionId', response.data.id, 24);
                setCookie('authKey', response.data.token, 24);
                setCookie('userEmail', email, 24);

                AlertManager.createAlert({
                    type: "success",
                    message: "Login successful. Redirecting to app dashboard.",
                    timeout: 1500,
                });

                setTimeout(() => {
                    window.location.href = '/app';
                }, 300);
            },
            error: (xhr, status, error) => {
                AlertManager.createAlert({
                    type: "danger",
                    message: "Login failed. Please try again later.",
                    timeout: 3000,
                });
                console.error('Login error: ', error);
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
});