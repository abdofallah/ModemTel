using IqraCore.Entities.Api;
using IqraInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers.Api.v1
{
    [ApiController]
    [Route("api/v1/numbers")]
    public class ApiV1PhoneNumbersController : ControllerBase
    {
        private readonly PhoneNumberManager _phoneNumberManager;

        public ApiV1PhoneNumbersController(PhoneNumberManager phoneNumberManager)
        {
            _phoneNumberManager = phoneNumberManager;
        }

        [HttpGet]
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

        [HttpGet("{id}")]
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
    }
}
