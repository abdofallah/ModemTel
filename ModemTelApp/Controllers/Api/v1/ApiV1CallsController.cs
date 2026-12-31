using MTCore.Entities.Api;
using MTCore.Models.Phone.Call;
using MTCore.Entities.Phone.Plan;
using MTInfrastructure.Managers.Api;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Plans;
using Microsoft.AspNetCore.Mvc;
using MTCore.Entities.Phone.Call;

namespace ModemTelApp.Controllers.Api.v1
{
    /// <summary>
    /// Endpoints for managing phone calls
    /// </summary>
    [ApiController]
    [Route("api/v1/calls")]
    public class ApiV1CallsController : ApiV1ControllerBase
    {
        private readonly CallManager _callManager;
        private readonly PhoneNumberManager _phoneNumberManager;
        private readonly PlanManager _planManager;

        public ApiV1CallsController(CallManager callManager, PhoneNumberManager phoneNumberManager, PlanManager planManager)
        {
            _callManager = callManager;
            _phoneNumberManager = phoneNumberManager;
            _planManager = planManager;
        }

        /// <summary>
        /// Initiate a new outbound call
        /// </summary>
        /// <remarks>
        /// Initiates a new outbound call from one of your phone numbers to a destination number.
        /// 
        /// Sample request:
        /// 
        ///     POST /api/v1/calls
        ///     {
        ///       "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///       "to": "+12025550198"
        ///     }
        ///
        /// Sample response:
        /// 
        ///     {
        ///       "data": {
        ///         "id": "6a8b9c7d6e5f4g3h2i1j",
        ///         "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///         "from": "+12025550198",
        ///         "to": "+18005551234",
        ///         "direction": "Outbound",
        ///         "status": "Ringing",
        ///         "startTime": "2023-07-01T12:34:56Z",
        ///         "mediaSession": {
        ///           "id": "7h8i9j0k1l2m3n4o5p",
        ///           "token": "abc123def456ghi789",
        ///           "webSocketUrl": "wss://example.com/ws/calls/6a8b9c7d6e5f4g3h2i1j"
        ///         }
        ///       }
        ///     }
        /// </remarks>
        /// <param name="model">Call information with destination number and source phone number ID</param>
        /// <returns>Call details including media session information</returns>
        /// <response code="200">Returns the call details</response>
        /// <response code="400">If the call cannot be initiated</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the phone number is not found</response>
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.NewResource)]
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

                if (!string.IsNullOrEmpty(model.StreamUrl) && !Uri.TryCreate(model.StreamUrl, UriKind.Absolute, out _))
                {
                    return BadRequest(new { error = new { message = "Invalid StreamUrl format", code = "invalid_stream_url" } });
                }

                if (!string.IsNullOrEmpty(model.StatusCallback) && !Uri.TryCreate(model.StatusCallback, UriKind.Absolute, out _))
                {
                    return BadRequest(new { error = new { message = "Invalid Status callback URL format", code = "missing_status_callback" } });
                }

                // Verify phone number ownership
                var phoneNumberResult = await _phoneNumberManager.GetPhoneNumberById(model.PhoneNumberId);
                if (!phoneNumberResult.Success || !phoneNumberResult.Data.IsActive)
                {
                    return NotFound(new { error = new { message = "Phone number not found or inactive", code = "invalid_phone_number" } });
                }

                // Initiate call
                var result = await _callManager.InitiateCall(model);
                if (!result.Success)
                {
                    if (PlanCodes.IsRefusal(result.Code))
                    {
                        var details = await _planManager.GetRefusalDetails(model.PhoneNumberId, PlanServiceEnum.Calls, model.To);
                        return BadRequest(new { error = new { message = result.Message, code = result.Code, details } });
                    }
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
        /// List recent calls
        /// </summary>
        /// <remarks>
        /// Returns a list of recent calls, with optional filtering by phone number and status.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "data": [
        ///         {
        ///           "id": "6a8b9c7d6e5f4g3h2i1j",
        ///           "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///           "from": "+12025550198",
        ///           "to": "+18005551234",
        ///           "direction": "Outbound",
        ///           "status": "Completed",
        ///           "startTime": "2023-07-01T12:34:56Z",
        ///           "endTime": "2023-07-01T12:40:12Z",
        ///           "durationSeconds": 316
        ///         }
        ///       ]
        ///     }
        /// </remarks>
        /// <param name="phoneNumberId">Optional. Filter calls by phone number ID</param>
        /// <param name="status">Optional. Filter calls by status (Ringing, InProgress, Completed, Failed, etc.)</param>
        /// <param name="limit">Optional. Maximum number of records to return (default: 100)</param>
        /// <param name="since">Optional. Only records created at or after this UTC time. The answer then has data and nextCursor</param>
        /// <param name="cursor">Optional. The nextCursor of the answer before, for older records</param>
        /// <returns>A list of call records</returns>
        /// <response code="200">Returns the list of calls</response>
        /// <response code="401">If the API key is invalid</response>
        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ApiNumberScope(ApiNumberScopeEnum.ResourceList)]
        public async Task<IActionResult> GetCalls(
            [FromQuery] string phoneNumberId = null,
            [FromQuery] string[] status = null,
            [FromQuery] int limit = 100,
            [FromQuery] string? since = null,
            [FromQuery] string? cursor = null
        )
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
                var result = await _callManager.GetCalls(AllowedNumberIds, phoneNumberId, status, limit, since, cursor);
                if (!result.Success)
                {
                    return BadRequest(new { error = new { message = result.Message, code = result.Code } });
                }

                if (!string.IsNullOrWhiteSpace(since) || !string.IsNullOrWhiteSpace(cursor)) return Ok(new { data = result.Data.Items, nextCursor = result.Data.NextCursor });
                return Ok(result.Data.Items);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = new { message = "An error occurred while processing your request", code = "server_error" } });
            }
        }

        /// <summary>
        /// Get details of a specific call
        /// </summary>
        /// <remarks>
        /// Returns detailed information about a specific call by its ID.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "data": {
        ///         "id": "6a8b9c7d6e5f4g3h2i1j",
        ///         "phoneNumberId": "5f7b9c1c8e9f3e2b1a0d8c7b",
        ///         "from": "+12025550198",
        ///         "to": "+18005551234",
        ///         "direction": "Outbound",
        ///         "status": "InProgress",
        ///         "startTime": "2023-07-01T12:34:56Z",
        ///         "answeredTime": "2023-07-01T12:35:10Z",
        ///         "mediaSession": {
        ///           "id": "7h8i9j0k1l2m3n4o5p",
        ///           "token": "abc123def456ghi789",
        ///           "webSocketUrl": "wss://example.com/ws/calls/6a8b9c7d6e5f4g3h2i1j"
        ///         }
        ///       }
        ///     }
        /// </remarks>
        /// <param name="id">The ID of the call</param>
        /// <returns>Details of the call</returns>
        /// <response code="200">Returns the call details</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the call is not found</response>
        [HttpGet("{id}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.Call)]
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

        /// <summary>
        /// Answer an incoming call
        /// </summary>
        /// <remarks>
        /// Answers an incoming call that is currently ringing.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "success": true
        ///     }
        /// </remarks>
        /// <param name="id">The ID of the call to answer</param>
        /// <returns>Success status</returns>
        /// <response code="200">If the call was answered successfully</response>
        /// <response code="400">If the call cannot be answered</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the call is not found</response>
        [HttpPost("{id}/answer")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.Call)]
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

        /// <summary>
        /// End an active or ringing call
        /// </summary>
        /// <remarks>
        /// Ends an active or ringing call, whether it's an outbound or inbound call.
        /// A call that was not answered yet gets the status Canceled and a no-answer status webhook.
        /// 
        /// Sample response:
        /// 
        ///     {
        ///       "success": true
        ///     }
        /// </remarks>
        /// <param name="id">The ID of the call to end</param>
        /// <returns>Success status</returns>
        /// <response code="200">If the call was ended successfully</response>
        /// <response code="400">If the call cannot be ended</response>
        /// <response code="401">If the API key is invalid</response>
        /// <response code="404">If the call is not found</response>
        [HttpPost("{id}/hangup")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ApiNumberScope(ApiNumberScopeEnum.Call)]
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
    }
}
