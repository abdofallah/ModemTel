using IqraCore.Entities.Api;
using IqraCore.Models.Phone.Call;
using IqraInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers.Api.v1
{
    [ApiController]
    [Route("api/v1/calls")]
    public class ApiV1CallsController : ControllerBase
    {
        private readonly CallManager _callManager;
        private readonly PhoneNumberManager _phoneNumberManager;

        public ApiV1CallsController(CallManager callManager, PhoneNumberManager phoneNumberManager)
        {
            _callManager = callManager;
            _phoneNumberManager = phoneNumberManager;
        }

        [HttpPost]
        public async Task<IActionResult> InitiateCall([FromBody] CallInitiateModel model)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Validate model
                if (string.IsNullOrEmpty(model.PhoneNumberId))
                {
                    return BadRequest(new { error = new { message = "Phone number ID is required", code = "missing_phone_number" } });
                }

                if (string.IsNullOrEmpty(model.To))
                {
                    return BadRequest(new { error = new { message = "Destination number is required", code = "missing_destination" } });
                }

                // Verify phone number ownership
                var phoneNumberResult = await _phoneNumberManager.GetPhoneNumberById(model.PhoneNumberId);
                if (!phoneNumberResult.Success || !phoneNumberResult.Data.IsActive)
                {
                    return NotFound(new { error = new { message = "Phone number not found or inactive", code = "invalid_phone_number" } });
                }

                // Initiate call
                var result = await _callManager.InitiateCall(apiKeyData.Id, model);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
                }

                return Ok(new { data = result.Data });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetCalls(
            [FromQuery] string phoneNumberId = null,
            [FromQuery] string status = null,
            [FromQuery] int limit = 100)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Validate phoneNumberId if provided
                if (!string.IsNullOrEmpty(phoneNumberId))
                {
                    var phoneNumberResult = await _phoneNumberManager.GetPhoneNumberById(phoneNumberId);
                    if (!phoneNumberResult.Success || !phoneNumberResult.Data.IsActive)
                    {
                        return NotFound(new { error = new { message = "Phone number not found or inactive", code = "invalid_phone_number" } });
                    }
                }

                // Get calls
                var result = await _callManager.GetCalls(phoneNumberId, status, limit);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
                }

                return Ok(new { data = result.Data });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetCallById(string id)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Get call details
                var result = await _callManager.GetCallById(id);
                if (!result.Success)
                {
                    return NotFound(new { error = new { message = result.Message, code = result.Code } });
                }

                return Ok(new { data = result.Data });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        [HttpPost("{id}/answer")]
        public async Task<IActionResult> AnswerCall(string id)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Answer the call
                var result = await _callManager.AnswerCall(id);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
                }

                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        [HttpPost("{id}/hangup")]
        public async Task<IActionResult> EndCall(string id)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // End the call
                var result = await _callManager.EndCall(id);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
                }

                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        [HttpPost("{id}/dtmf")]
        public async Task<IActionResult> SendDtmf(string id, [FromBody] DtmfSendModel model)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Validate model
                if (string.IsNullOrEmpty(model.Digits))
                {
                    return BadRequest(new { error = new { message = "DTMF digits are required", code = "missing_digits" } });
                }

                // Send DTMF
                var result = await _callManager.SendDtmf(id, model.Digits);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
                }

                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        [HttpGet("{id}/media")]
        public async Task<IActionResult> GetMediaSession(string id)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Get media session details
                var result = await _callManager.GetMediaSession(id);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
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
