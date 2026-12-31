using MTCore.Entities.Helpers;
using MTCore.Entities.PhoneNumber;
using MTCore.Models.Phone.PhoneNumber;
using MTInfrastructure.Managers.Phone;
using Microsoft.AspNetCore.Mvc;

namespace ModemTelApp.Controllers.App.User
{
    public class AppPhoneNumbersController : DashboardControllerBase
    {
        private readonly PhoneNumberManager _phoneNumberManager;

        public AppPhoneNumbersController(PhoneNumberManager phoneNumberManager)
        {
            _phoneNumberManager = phoneNumberManager;
        }

        [HttpGet("/app/phone-numbers")]
        public async Task<FunctionReturnResult<List<PhoneNumberResponseModel>>> GetPhoneNumbers()
        {
            // todo returning all as in admin mode
            return await _phoneNumberManager.GetPhoneNumbers(null);
        }

        [HttpGet("/app/phone-numbers/{id}")]
        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> GetPhoneNumberById(string id)
        {
            return await _phoneNumberManager.GetPhoneNumberById(id);
        }

        [HttpPost("/app/phone-numbers")]
        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> CreatePhoneNumber([FromBody] PhoneNumberCreateModel model)
        {
            return await _phoneNumberManager.CreatePhoneNumber(CurrentUser.Email, model);
        }

        [HttpPut("/app/phone-numbers/{id}")]
        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> UpdatePhoneNumber(string id, [FromBody] PhoneNumberUpdateModel model)
        {
            return await _phoneNumberManager.UpdatePhoneNumber(id, model);
        }

        [HttpPut("/app/phone-numbers/{id}/recording")]
        public async Task<FunctionReturnResult<PhoneNumberResponseModel>> SaveRecordingSettings(string id, [FromBody] PhoneNumberRecordingData model)
        {
            return await _phoneNumberManager.SaveRecordingSettings(id, model);
        }

        [HttpDelete("/app/phone-numbers/{id}")]
        public async Task<FunctionReturnResult> DeletePhoneNumber(string id)
        {
            return await _phoneNumberManager.DeletePhoneNumber(id);
        }
    }
}
