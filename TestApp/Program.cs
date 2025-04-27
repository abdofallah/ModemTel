using NAudio.CoreAudioApi;

namespace TestApp
{
    internal class Program
    {
        static void Main(string[] args)
        {
            var enumerator = new MMDeviceEnumerator();
            var allDevices = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);

            var ACInterfaceSpeaker = allDevices[1];

            Console.WriteLine("TEST");
        }
    }
}
