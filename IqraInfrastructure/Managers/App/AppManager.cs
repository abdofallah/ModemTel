using IqraCore.Entities.App;
using IqraInfrastructure.Repositories.App;

namespace IqraInfrastructure.Managers.App
{
    public class AppManager
    {
        private readonly AppRepository _appRepository;

        private AppInformationData _appInformation;       

        public AppManager(AppRepository appRepository) {
            _appRepository = appRepository;     
        }

        public async Task CheckAndIntializeApp(string currentVersion)
        {
            var appInformationData = await _appRepository.GetAppInformationData();
            if (appInformationData == null)
            {
                appInformationData = new AppInformationData()
                {
                    IsInitalized = false,
                    Version = currentVersion
                };

                if ((await UpdateAppInformation(appInformationData)) == false)
                {
                    throw new Exception("AppManager:CheckAndIntializeApp: Unable to initialize app, failed to update app information");
                }
            }

            _appInformation = appInformationData;
        }

        public async Task CheckAppForUpdate()
        {
            // TODO IMPLEMENT CHECK APP FOR UPDATE AND ASK USER TO UPDATE
            // MAKE SURE TO IMPLEMENT NOT ONLY APP VERSION ON SERVER SIDE BUT WHETHER THE CURRENT VERSION IS NO LONGER ALLOWED TO WORK
        }

        public AppInformationData? GetAppInformationData() {
            return _appInformation;
        }

        public async Task<bool> UpdateAppInformation(AppInformationData appInformationData) {
            var updateResult = await _appRepository.AddOrUpdateAppInformationData(appInformationData);
            if (!updateResult)
            {
                return false;
            }

            _appInformation = appInformationData;
            return true;
        }
    }
}
