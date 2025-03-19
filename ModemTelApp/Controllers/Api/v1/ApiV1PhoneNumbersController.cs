using MTCore.Entities.Api;
using MTInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.Api.v1
{
    /// <summary>
    /// Endpoints for managing phone numbers
    /// </summary>
    [ApiController]
    [Route("api/v1/numbers")]
    public class ApiV1PhoneNumbersController : ControllerBase
    {
        private readonly PhoneNumberManager _phoneNumberManager;

        public ApiV1PhoneNumbersController(PhoneNumberManager phoneNumberManager)
        {
            _phoneNumberManager = phoneNumberManager;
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
                var activeNumbers = result.Data.Where(n => n.IsActive).ToList();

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
        ///         "webhookUrl": "https://example.com/webhooks",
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
        ///         "webhookUrl": "https://example.com/webhooks",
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
