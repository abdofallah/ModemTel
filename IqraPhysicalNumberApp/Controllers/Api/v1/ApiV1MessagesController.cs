using IqraCore.Entities.Api;
using IqraCore.Models.Phone.Message;
using IqraInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace IqraPhysicalNumberApp.Controllers.Api.v1
{
    /// <summary>
    /// Endpoints for managing SMS messages
    /// </summary>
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

        /// <summary>
        /// Send a new SMS message
        /// </summary>
        /// <remarks>
        /// Sends a new SMS message from one of your phone numbers to a destination number.
        /// 
        /// Sample request:
        /// 
        ///     POST /api/v1/messages
        ///     {
        ///       "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///       "to": "+12025550198",
        ///       "body": "Hello from the API!"
        ///     }
        ///
        /// Sample response:
        /// 
        ///     {
        ///       "data": {
        ///         "id": "6a8b9c7d6e5f4g3h2i1j",
        ///         "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///         "from": "+14155551234",
        ///         "to": "+12025550198",
        ///         "body": "Hello from the API!",
        ///         "direction": "Outbound",
        ///         "status": "Sent",
        ///         "createdAt": "2023-07-01T12:34:56Z",
        ///         "sentAt": "2023-07-01T12:34:57Z"
        ///       }
        ///     }
        /// </remarks>
        /// <param name="model">Message information with destination number, source phone number ID, and message body</param>
        /// <returns>Message details</returns>
        /// <response code="200">Returns the message details</response>
        /// <response code="400">If the message cannot be sent</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the phone number is not found</response>
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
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

        /// <summary>
        /// List recent messages
        /// </summary>
        /// <remarks>
        /// Returns a list of recent messages, with optional filtering by phone number and direction.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "data": [
        ///         {
        ///           "id": "6a8b9c7d6e5f4g3h2i1j",
        ///           "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///           "from": "+14155551234",
        ///           "to": "+12025550198",
        ///           "body": "Hello from the API!",
        ///           "direction": "Outbound",
        ///           "status": "Delivered",
        ///           "createdAt": "2023-07-01T12:34:56Z",
        ///           "sentAt": "2023-07-01T12:34:57Z",
        ///           "deliveredAt": "2023-07-01T12:35:01Z"
        ///         }
        ///       ]
        ///     }
        /// </remarks>
        /// <param name="phoneNumberId">Optional. Filter messages by phone number ID</param>
        /// <param name="direction">Optional. Filter messages by direction (Inbound or Outbound)</param>
        /// <param name="limit">Optional. Maximum number of records to return (default: 100)</param>
        /// <returns>A list of message records</returns>
        /// <response code="200">Returns the list of messages</response>
        /// <response code="401">If the API key is invalid</response>
        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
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

        /// <summary>
        /// Get details of a specific message
        /// </summary>
        /// <remarks>
        /// Returns detailed information about a specific message by its ID.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "data": {
        ///         "id": "6a8b9c7d6e5f4g3h2i1j",
        ///         "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///         "from": "+14155551234",
        ///         "to": "+12025550198",
        ///         "body": "Hello from the API!",
        ///         "direction": "Outbound",
        ///         "status": "Delivered",
        ///         "createdAt": "2023-07-01T12:34:56Z",
        ///         "sentAt": "2023-07-01T12:34:57Z",
        ///         "deliveredAt": "2023-07-01T12:35:01Z"
        ///       }
        ///     }
        /// </remarks>
        /// <param name="id">The ID of the message</param>
        /// <returns>Details of the message</returns>
        /// <response code="200">Returns the message details</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the message is not found</response>
        [HttpGet("{id}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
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
