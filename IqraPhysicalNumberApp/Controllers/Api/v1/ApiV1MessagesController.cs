using IqraCore.Entities.Api;
using IqraCore.Models.Phone.Message;
using IqraInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers.Api.v1
{
    [ApiController]
    [Route("api/v1/messages")]
    public class ApiV1MessagesController : ControllerBase
    {
        private readonly MessageManager _messageManager;
        private readonly PhoneNumberManager _phoneNumberManager;

        public ApiV1MessagesController(MessageManager messageManager, PhoneNumberManager phoneNumberManager)
        {
            _messageManager = messageManager;
            _phoneNumberManager = phoneNumberManager;
        }

        [HttpPost]
        public async Task<IActionResult> SendMessage([FromBody] MessageSendModel model)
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

                if (string.IsNullOrEmpty(model.Body))
                {
                    return BadRequest(new { error = new { message = "Message body is required", code = "missing_body" } });
                }

                // Verify phone number ownership
                var phoneNumberResult = await _phoneNumberManager.GetPhoneNumberById(model.PhoneNumberId);
                if (!phoneNumberResult.Success || !phoneNumberResult.Data.IsActive)
                {
                    return NotFound(new { error = new { message = "Phone number not found or inactive", code = "invalid_phone_number" } });
                }

                // Send message
                var result = await _messageManager.SendMessage(apiKeyData.Id, model);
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
        public async Task<IActionResult> GetMessages(
            [FromQuery] string phoneNumberId = null,
            [FromQuery] string direction = null,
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

                // Get messages
                var result = await _messageManager.GetMessages(phoneNumberId, direction, limit);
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
        public async Task<IActionResult> GetMessageById(string id)
        {
            try
            {
                // Get the API key from the middleware
                var apiKeyData = HttpContext.Items["ApiKeyData"] as ApiKeyData;
                if (apiKeyData == null)
                {
                    return Unauthorized(new { error = new { message = "Invalid API key", code = "unauthorized" } });
                }

                // Get message details
                var result = await _messageManager.GetMessageById(id);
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
    }
}
