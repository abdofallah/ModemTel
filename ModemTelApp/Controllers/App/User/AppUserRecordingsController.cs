using MTCore.Entities.Helpers;
using MTCore.Interfaces.Audio;
using MTCore.Models.Audio;
using MTCore.Models.Phone.Call;
using MTInfrastructure.Managers.Recordings;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App.User
{
    public class AppUserRecordingsController : DashboardControllerBase
    {
        private readonly RecordingManager _recordingManager;
        private readonly ITTSService _ttsService;

        public AppUserRecordingsController(RecordingManager recordingManager, ITTSService ttsService)
        {
            _recordingManager = recordingManager;
            _ttsService = ttsService;
        }

        [HttpGet("/app/voices")]
        public FunctionReturnResult<List<SpeechVoiceModel>> GetVoices()
        {
            return new FunctionReturnResult<List<SpeechVoiceModel>> { Success = true, Data = _ttsService.GetVoices() };
        }

        [HttpGet("/app/recordings")]
        public async Task<FunctionReturnResult<RecordingListModel>> GetRecordings([FromQuery] RecordingListRequestModel request)
        {
            return await _recordingManager.GetRecordings(request);
        }

        [HttpGet("/app/recordings/{id}")]
        public async Task<FunctionReturnResult<RecordingModel>> GetRecording(string id)
        {
            return await _recordingManager.GetRecording(id);
        }

        [HttpGet("/app/recordings/{id}/file")]
        public async Task<IActionResult> GetFile(string id)
        {
            var result = await _recordingManager.OpenFile(id);
            if (!result.Success) return NotFound(new FunctionReturnResult { Code = result.Code, Message = result.Message });
            return File(result.Data!.Content, RecordingManager.ContentType, true);
        }

        [HttpGet("/app/recordings/{id}/download")]
        public async Task<IActionResult> DownloadFile(string id)
        {
            var result = await _recordingManager.OpenFile(id);
            if (!result.Success) return NotFound(new FunctionReturnResult { Code = result.Code, Message = result.Message });
            return File(result.Data!.Content, RecordingManager.ContentType, result.Data.DownloadName, true);
        }

        [HttpDelete("/app/recordings/{id}")]
        public async Task<FunctionReturnResult> DeleteRecording(string id)
        {
            return await _recordingManager.DeleteRecording(id);
        }
    }
}
