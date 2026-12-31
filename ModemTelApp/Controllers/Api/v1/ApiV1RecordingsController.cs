using Microsoft.AspNetCore.Mvc;
using MTCore.Entities.Helpers;
using MTCore.Models.Phone.Call;
using MTInfrastructure.Managers.Api;
using MTInfrastructure.Managers.Recordings;

namespace ModemTelApp.Controllers.Api.v1
{
    [Route("api/v1/recordings")]
    [ApiController]
    public class ApiV1RecordingsController : ApiV1ControllerBase
    {
        private readonly RecordingManager _recordingManager;

        public ApiV1RecordingsController(RecordingManager recordingManager)
        {
            _recordingManager = recordingManager;
        }

        /// <summary>
        /// Get a page of call recordings, newest first
        /// </summary>
        [HttpGet]
        [ApiNumberScope(ApiNumberScopeEnum.ResourceList)]
        public async Task<IActionResult> GetRecordings(
            [FromQuery] string? phoneNumberId = null,
            [FromQuery] string? callId = null,
            [FromQuery] string? direction = null,
            [FromQuery] string? from = null,
            [FromQuery] string? to = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25)
        {
            var request = new RecordingListRequestModel
            {
                PhoneNumberId = phoneNumberId,
                CallId = callId,
                Direction = direction,
                From = from,
                To = to,
                Page = page,
                PageSize = pageSize
            };
            var result = await _recordingManager.GetRecordings(request, AllowedNumberIds);
            return result.Success ? Ok(new { data = result.Data }) : BadRequest(CreateError(result.Code, result.Message));
        }

        /// <summary>
        /// Get details of a recording
        /// </summary>
        [HttpGet("{id}")]
        [ApiNumberScope(ApiNumberScopeEnum.Recording)]
        public async Task<IActionResult> GetRecording(string id)
        {
            var result = await _recordingManager.GetRecording(id);
            return result.Success ? Ok(new { data = result.Data }) : NotFound(CreateError(result.Code, result.Message));
        }

        /// <summary>
        /// Download a recording as a stereo WAV file. Left is the other person, right is ModemTel
        /// </summary>
        [HttpGet("{id}/file")]
        [ApiNumberScope(ApiNumberScopeEnum.Recording)]
        public async Task<IActionResult> GetFile(string id)
        {
            var result = await _recordingManager.OpenFile(id);
            if (!result.Success) return NotFound(CreateError(result.Code, result.Message));
            return File(result.Data!.Content, RecordingManager.ContentType, result.Data.DownloadName, true);
        }

        /// <summary>
        /// Delete a recording
        /// </summary>
        [HttpDelete("{id}")]
        [ApiNumberScope(ApiNumberScopeEnum.Recording)]
        public async Task<IActionResult> DeleteRecording(string id)
        {
            var result = await _recordingManager.DeleteRecording(id);
            if (result.Success) return Ok(new { data = new { id, deleted = true } });

            object error = CreateError(result.Code, result.Message);
            return result.Code switch
            {
                "DeleteRecording:NOT_FOUND" => NotFound(error),
                "DeleteRecording:IN_PROGRESS" => Conflict(error),
                _ => StatusCode(500, error)
            };
        }

        private static object CreateError(string? code, string? message) => new { error = new { message, code } };
    }
}
