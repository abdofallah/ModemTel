using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Runtime;
using SerialPortInternal = Serialib_Port.SerialPort;

namespace TestApp
{
    internal class Program
    {
        static void Main(string[] args)
        {
            StreamAudio();





            var waveFormat = new WaveFormat(8000, 16, 1);

            var enumerator = new MMDeviceEnumerator();
            var allDevices = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);

            var ACInterfaceSpeaker = allDevices[1];

            // Capture
            var _waveOutDevice = new WasapiOut(ACInterfaceSpeaker, AudioClientShareMode.Shared, true, 10);
            RawSourceWaveStream _waveOutProvider = new RawSourceWaveStream(File.OpenRead("C:\\Users\\darks\\Documents\\Audacity\\elevnlabs8k.raw"), waveFormat);
            _waveOutDevice.Init(_waveOutProvider);
            _waveOutDevice.Play();
            while (_waveOutDevice.PlaybackState == PlaybackState.Playing)
            {
                Thread.Sleep(100);
            }

            Main(null);

            Console.WriteLine("TEST");
        }

        public static void StreamAudio()
        {
            string portName = "COM46";
            int baudRate = 115200;
            string filePath = "C:\\Users\\darks\\Documents\\Audacity\\elevnlabs.raw";
            int bufferSize = 4096; // Define buffer size once

            var waveFormat = new WaveFormat(8000, 16, 1);
            // Calculate bytes per second for timing: SampleRate * BlockAlign
            // BlockAlign = Channels * (BitsPerSample / 8)
            int bytesPerMillisecond = waveFormat.AverageBytesPerSecond / 1000; // More accurate timing

            try
            {
                // Use 'using' for automatic disposal
                using (var audioSerialPort = new SerialPortInternal())
                using (var fileStream = File.OpenRead(filePath))
                using (var waveStream = new RawSourceWaveStream(fileStream, waveFormat))
                {
                    audioSerialPort.Open(portName, (uint)baudRate);
                    Console.WriteLine($"Opened {portName}. Streaming audio...");

                    byte[] buffer = new byte[bufferSize]; // Create buffer outside the loop
                    int bytesRead;

                    while (true) // Main streaming loop
                    {
                        // Read data into the buffer starting at offset 0
                        bytesRead = waveStream.Read(buffer, 0, buffer.Length);

                        if (bytesRead > 0)
                        {
                            // Write the actual number of bytes read to the serial port
                            // Adjust if WriteBytes signature is (buffer, offset, count)
                            audioSerialPort.WriteBytes(buffer, 1000);
                            // Example for (buffer, offset, count):
                            // audioSerialPort.WriteBytes(buffer, 0, bytesRead);

                            // --- Pacing ---
                            // Calculate the duration of the audio chunk sent
                            int chunkDurationMs = bytesRead / bytesPerMillisecond;

                            // Sleep for the duration of the audio chunk to pace the streaming
                            if (chunkDurationMs > 0)
                            {
                                Thread.Sleep(chunkDurationMs);
                            }
                            // Add a small extra delay if needed for serial buffer/processing time,
                            // but start with pacing based on audio duration.
                            // Thread.Sleep(10); // Optional small extra delay
                        }
                        else
                        {
                            // End of stream reached
                            Console.WriteLine("End of file reached. Looping...");
                            waveStream.Seek(0, SeekOrigin.Begin); // Reset stream position to the beginning
                                                                  // No need to reset a separate 'totalBytesRead' counter
                                                                  // Optionally add a small delay before looping again
                                                                  // Thread.Sleep(50);
                        }
                    }
                } // using statements automatically dispose/close waveStream, fileStream, audioSerialPort here
            }
            catch (FileNotFoundException)
            {
                Console.Error.WriteLine($"Error: Audio file not found at {filePath}");
            }
            catch (UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Error: Access denied for serial port {portName} or file {filePath}.");
            }
            catch (IOException ex) // Covers serial port errors
            {
                Console.Error.WriteLine($"Error during serial communication or file IO: {ex.Message}");
            }
            catch (Exception ex) // Catch other potential errors
            {
                Console.Error.WriteLine($"An unexpected error occurred: {ex.Message}");
            }
        }
    }
}
