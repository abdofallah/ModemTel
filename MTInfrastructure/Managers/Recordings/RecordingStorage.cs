using MongoDB.Bson;

namespace MTInfrastructure.Managers.Recordings
{
    public class RecordingStorage
    {
        private readonly string _folder;
        private readonly Func<string, long> _readFreeBytes;

        public RecordingStorage(string folder, string? webRoot, Func<string, long>? readFreeBytes = null)
        {
            _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            _readFreeBytes = readFreeBytes ?? (path => new DriveInfo(path).AvailableFreeSpace);

            if (!string.IsNullOrEmpty(webRoot) && IsInside(_folder, Path.GetFullPath(webRoot)))
            {
                throw new InvalidOperationException("Recordings:Folder must not be inside wwwroot.");
            }
        }

        public string GetPath(string recordingId)
        {
            if (!ObjectId.TryParse(recordingId, out var id)) throw new ArgumentException("Invalid recording id", nameof(recordingId));
            return Path.Combine(_folder, $"{id}.wav");
        }

        public bool IsUsable()
        {
            try
            {
                Directory.CreateDirectory(_folder);
                using var probe = new FileStream(Path.Combine(_folder, $"{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        public long? GetFreeBytes()
        {
            try
            {
                return _readFreeBytes(_folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }

        public StereoWavFile Create(string recordingId, int sampleRate)
        {
            Directory.CreateDirectory(_folder);
            return new StereoWavFile(GetPath(recordingId), sampleRate);
        }

        public Stream? OpenRead(string recordingId)
        {
            try
            {
                return new FileStream(GetPath(recordingId), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public bool HasFile(string recordingId) => File.Exists(GetPath(recordingId));

        public long Repair(string recordingId)
        {
            string path = GetPath(recordingId);
            return File.Exists(path) ? StereoWavFile.Repair(path) : 0;
        }

        public void Delete(string recordingId)
        {
            string path = GetPath(recordingId);
            if (File.Exists(path)) File.Delete(path);
        }

        private static bool IsInside(string path, string folder)
        {
            string relative = Path.GetRelativePath(folder, path);
            return relative == "." || (!Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..");
        }
    }
}
