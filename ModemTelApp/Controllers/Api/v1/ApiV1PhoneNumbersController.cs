using MTCore.Entities.Api;
using MTInfrastructure.Managers.Api;
using MTInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.Api.v1
{
    /// <summary>
    /// Endpoints for managing phone numbers
    /// </summary>
    [ApiController]
    [Route("api/v1/numbers")]
    public class ApiV1PhoneNumbersController : ApiV1ControllerBase
    {
        private readonly PhoneNumberManager _phoneNumberManager;
        private readonly PlanManager _planManager;
        private readonly BalanceCheckManager _balanceCheckManager;

        public ApiV1PhoneNumbersController(PhoneNumberManager phoneNumberManager, PlanManager planManager, BalanceCheckManager balanceCheckManager)
        {
            _phoneNumberManager = phoneNumberManager;
            _planManager = planManager;
            _balanceCheckManager = balanceCheckManager;
        }

        /// <summary>
        /// Get the SIM plan of a phone number and what is left of it
        /// </summary>
        /// <param name="id">The ID of the phone number</param>
        /// <response code="200">Returns the plan</response>
        /// <response code="404">If the phone number or its plan is not found</response>
        [HttpGet("{id}/plan")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.Number)]
        public async Task<IActionResult> GetPlan(string id)
        {
            var result = await _planManager.GetPlan(id);
            if (!result.Success) return NotFound(new { error = new { message = result.Message, code = result.Code } });
            if (result.Data?.Plan == null) return NotFound(new { error = new { message = "This phone number has no plan", code = "GetPlan:NO_PLAN" } });

            var plan = result.Data.Plan;
            return Ok(new { data = new { phoneNumberId = id, name = plan.Name, price = plan.Price, currency = plan.Currency, renewsAutomatically = plan.Cycle.RenewsAutomatically, state = result.Data.State } });
        }

        /// <summary>
        /// Start a balance check for a phone number
        /// </summary>
        /// <remarks>
        /// Returns at once. Read the plan again to see the result. A balance can be checked once every 15 minutes.
        /// </remarks>
        /// <param name="id">The ID of the phone number</param>
        /// <response code="202">The balance check was started</response>
        /// <response code="400">If the balance check cannot start now</response>
        /// <response code="404">If the phone number is not found</response>
        [HttpPost("{id}/plan/sync")]
        [ProducesResponseType(StatusCodes.Status202Accepted)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.Number)]
        public async Task<IActionResult> StartPlanSync(string id)
        {
            var result = await _balanceCheckManager.StartSync(id, true);
            if (!result.Success)
            {
                var body = new { error = new { message = result.Message, code = result.Code } };
                return result.Code == "StartPlanRun:NOT_FOUND" ? NotFound(body) : BadRequest(body);
            }
            return Accepted(new { data = new { id = result.Data!.Id, phoneNumberId = id, status = result.Data.Status, startedAt = result.Data.StartedAt } });
        }

        /// <summary>
        /// List all phone numbers associated with your account
        /// </summary>
        /// <remarks>
        /// Returns a list of all phone numbers that are active and available to use with your API key.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "data": [
        ///         {
        ///           "id": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///           "countryCode": "OM",
        ///           "number": "2025550198",
        ///           "friendlyName": "Office Line",
        ///           "canMakeCalls": true,
        ///           "canSendSms": true
        ///         }
        ///       ]
        ///     }
        /// </remarks>
        /// <returns>A list of phone numbers</returns>
        /// <response code="200">Returns the list of phone numbers</response>
        /// <response code="401">If the API key is invalid</response>
        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ApiNumberScope(ApiNumberScopeEnum.NumberList)]
        public async Task<IActionResult> GetPhoneNumbers()
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Get phone numbers for this user
                var result = await _phoneNumberManager.GetPhoneNumbers(apiKeyData.UserId);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
                }

                // Filter out inactive numbers
                var activeNumbers = result.Data.Where(n => n.IsActive && ApiNumberGuard.CanUse(apiKeyData, n.Id)).ToList();

                return Ok(new { data = activeNumbers });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        /// <summary>
        /// Get details of a specific phone number
        /// </summary>
        /// <remarks>
        /// Returns detailed information about a specific phone number by its ID.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "data": {
        ///         "id": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///         "countryCode": "OM",
        ///         "number": "2025550198",
        ///         "friendlyName": "Office Line",
        ///         "canMakeCalls": true,
        ///         "canSendSms": true,
        ///         "incomingCallEventWebhookUrl": "https://example.com/webhooks/calls",
        ///         "incomingSMSEventWebhookUrl": "https://example.com/webhooks/messages",
        ///         "isActive": true,
        ///         "isInUse": false
        ///       }
        ///     }
        /// </remarks>
        /// <param name="id">The ID of the phone number</param>
        /// <returns>Details of the phone number</returns>
        /// <response code="200">Returns the phone number details</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the phone number is not found</response>
        [HttpGet("{id}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.Number)]
        public async Task<IActionResult> GetPhoneNumberById(string id)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Get phone number details
                var result = await _phoneNumberManager.GetPhoneNumberById(id);
                if (!result.Success)
                {
                    return NotFound(new { error = new { message = result.Message, code = result.Code } });
                }

                // Verify the phone number belongs to this user
                if (result.Data.IsActive == false)
                {
                    return NotFound(new { error = new { message = "Phone number not found or inactive", code = "not_found" } });
                }

                return Ok(new { data = result.Data });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        /// <summary>
        /// Get phone number by country code and number
        /// </summary>
        /// <remarks>
        /// Returns detailed information about a specific phone number by its country code and number.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "data": {
        ///         "id": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///         "countryCode": "OM",
        ///         "number": "2025550198",
        ///         "friendlyName": "Office Line",
        ///         "canMakeCalls": true,
        ///         "canSendSms": true,
        ///         "incomingCallEventWebhookUrl": "https://example.com/webhooks/calls",
        ///         "incomingSMSEventWebhookUrl": "https://example.com/webhooks/messages",
        ///         "isActive": true,
        ///         "isInUse": false
        ///       }
        ///     }
        /// </remarks>
        /// <param name="countryCode">The country code of the phone number (e.g. AE, OM or SA)</param>
        /// <param name="number">The phone number without country code (e.g., "2025550198")</param>
        /// <returns>Details of the phone number</returns>
        /// <response code="200">Returns the phone number details</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the phone number is not found</response>
        [HttpGet("{countryCode}-{number}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.NumberAddress)]
        public async Task<IActionResult> GetPhoneNumberByCountryCodeAndNumber(string countryCode, string number)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Validate the input parameters
                if (string.IsNullOrEmpty(countryCode) || string.IsNullOrEmpty(number))
                {
                    return BadRequest(new { error = new { message = "Country code and number are required", code = "invalid_parameters" } });
                }

                // Get phone number by country code and number
                var result = await _phoneNumberManager.GetPhoneNumberByCountryCodeAndNumber(apiKeyData.UserId, countryCode, number);
                if (!result.Success)
                {
                    return NotFound(new { error = new { message = result.Message, code = result.Code } });
                }

                // Verify the phone number is active
                if (result.Data.IsActive == false)
                {
                    return NotFound(new { error = new { message = "Phone number not found or inactive", code = "not_found" } });
                }

                return Ok(new { data = result.Data });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }
    }
}
