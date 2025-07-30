using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using MTCore.Entities.Enums;
using MTCore.Entities.Modem;
using MTCore.Entities.Modem.Quectel;
using MTInfrastructure.Helpers.PlatformInterop.Windows;

// Alias common types for brevity
using SafeDevInst = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.SafeDevInst;
using CONFIGRET = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.CONFIGRET;
using CM_DRP = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.CM_DRP;
using DN_STATUS = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.DN_STATUS;
// Aliases for Notification Types ---
using SafeCmNotificationHandle = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.SafeCmNotificationHandle;
using PCM_NOTIFY_CALLBACK = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.PCM_NOTIFY_CALLBACK;
using CM_NOTIFY_FILTER = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.CM_NOTIFY_FILTER;
using CM_NOTIFY_ACTION = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.CM_NOTIFY_ACTION;
using CM_NOTIFY_EVENT_DATA = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32.CM_NOTIFY_EVENT_DATA;
using System.Collections.Immutable;
using NAudio.CoreAudioApi;

namespace MTInfrastructure.Helpers.FindModemModules
{
    [SupportedOSPlatform("windows")]
    public static class FindModemModulesWindows
    {
        // --- Constants ---
        private const string SIMCOM_VID = "1E0E";
        private const string SIMCOM_7600_PID = "9001";
        private const string SIMCOM_7670_PID = "9011";

        private const string QUECTEL_VID = "2C7C";
        private const string QUECTEL_EG25_PID = "0125";

        // GUID for USB devices used in notifications
        private static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");
        private static readonly DN_STATUS RequiredStatus = DN_STATUS.STARTED | DN_STATUS.DRIVER_LOADED;

        // --- State ---
        private static readonly ConcurrentDictionary<string, DetectedModemHardwareInfo> _detectedModems = new ConcurrentDictionary<string, DetectedModemHardwareInfo>();
        private static volatile ImmutableList<DetectedModemHardwareInfo> _cachedModemList = ImmutableList<DetectedModemHardwareInfo>.Empty;
        private static SafeCmNotificationHandle _notificationHandle = null;
        private static PCM_NOTIFY_CALLBACK _cmNotifyCallbackDelegate;
        private static bool _isInitialized = false;
        private static readonly object _initLock = new object();
        private static CancellationTokenSource _cts = new CancellationTokenSource(); // To signal shutdown

        public static event EventHandler ModemListChanged;

        private static readonly SemaphoreSlim _scanModemSemaphore = new SemaphoreSlim(1, 1);

        // --- Public API ---
        public static void Initialize()
        {
            lock (_initLock)
            {
                if (_isInitialized) return;

                _cts = new CancellationTokenSource();
                _cmNotifyCallbackDelegate = new PCM_NOTIFY_CALLBACK(HandleCmDeviceChangeCallback);

                try
                {
                    ScanForModems();
                    RegisterForDeviceNotifications();
                    _isInitialized = true;
                }
                catch (Exception ex)
                {
                    ShutdownInternal();
                }
            }
        }

        public static ImmutableList<DetectedModemHardwareInfo> FindModules()
        {
            return _cachedModemList;
        }

        public static void Shutdown()
        {
            lock (_initLock)
            {
                if (!_isInitialized) return;
                ShutdownInternal();
            }
        }
        private static void ShutdownInternal()
        {
            _cts?.Cancel();
            UnregisterDeviceNotifications();

            _cmNotifyCallbackDelegate = null;

            _detectedModems.Clear();
            _isInitialized = false;
            _cts?.Dispose();
            _cts = null;
        }

        private static void ScanForModems()
        {
            _scanModemSemaphore.Wait();

            try
            {
                var foundInstanceIds = new HashSet<string>();
                bool listChanged = false;
                List<string> deviceIdList;

                var retList = WindowsNative.CfgMgr32.CM_Get_Device_ID_List(null, out deviceIdList);
                if (retList != CONFIGRET.CR_SUCCESS)
                {
                    if (retList == CONFIGRET.CR_NO_SUCH_VALUE)
                    {
                        deviceIdList = new List<string>();
                    }
                    else
                    {
                        return;
                    }
                }

                foreach (string instanceId in deviceIdList)
                {
                    if (_cts.IsCancellationRequested) break;

                    SafeDevInst devInst = null;
                    try
                    {
                        var retLocate = WindowsNative.CfgMgr32.CM_Locate_DevNode(out devInst, instanceId, WindowsNative.CfgMgr32.CM_LOCATE_DEVINST.NORMAL);
                        if (retLocate != CONFIGRET.CR_SUCCESS || devInst == null || devInst.IsInvalid)
                        {
                            continue;
                        }

                        var retStatus = WindowsNative.CfgMgr32.CM_Get_DevNode_Status(out var status, out var problem, devInst, 0);
                        if (retStatus != CONFIGRET.CR_SUCCESS || (status & RequiredStatus) != RequiredStatus)
                        {
                            continue;
                        }

                        var retHwId = WindowsNative.CfgMgr32.CM_Get_DevNode_Registry_Property(devInst, CM_DRP.HARDWAREID, out _, out string[] hardwareIds);
                        if (retHwId != CONFIGRET.CR_SUCCESS || hardwareIds == null || hardwareIds.Length == 0)
                        {
                            continue;
                        }

                        var retClass = WindowsNative.CfgMgr32.CM_Get_DevNode_Registry_Property(devInst, CM_DRP.CLASS, out _, out string deviceClass);
                        if (retClass != CONFIGRET.CR_SUCCESS || deviceClass != "USB")
                        {
                            continue;
                        }

                        DetectedModemHardwareInfo modemInfo = null;
                        ModemTypeEnum modemType = ModemTypeEnum.Unknown;

                        foreach (var hwId in hardwareIds)
                        {
                            if (hwId.Contains($"VID_{SIMCOM_VID}", StringComparison.OrdinalIgnoreCase) &&
                                (hwId.Contains($"PID_{SIMCOM_7600_PID}", StringComparison.OrdinalIgnoreCase) || hwId.Contains($"PID_{SIMCOM_7670_PID}", StringComparison.OrdinalIgnoreCase))
                            )
                            {
                                modemType = ModemTypeEnum.Simcom7600;
                                break;
                            }
                            if (hwId.Contains($"VID_{QUECTEL_VID}", StringComparison.OrdinalIgnoreCase) &&
                                hwId.Contains($"PID_{QUECTEL_EG25_PID}", StringComparison.OrdinalIgnoreCase))
                            {
                                modemType = ModemTypeEnum.QuectelEG25;
                                break;
                            }
                        }

                        if (modemType != ModemTypeEnum.Unknown)
                        {
                            modemInfo = ProcessModemDevice(devInst, instanceId, modemType);
                            if (modemInfo != null)
                            {
                                foundInstanceIds.Add(instanceId);
                                _detectedModems.AddOrUpdate(instanceId,
                                (key) =>
                                {
                                    listChanged = true;
                                    return modemInfo;
                                },
                                (key, existing) =>
                                {
                                    if (!AreModemsEqual(existing, modemInfo))
                                    {
                                        listChanged = true;
                                    }
                                    return modemInfo;
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"FindModemModulesWindows: Error processing device {instanceId}: {ex.Message}");
                    }
                    finally
                    {
                        devInst?.Dispose();
                    }
                }

                if (_cts.IsCancellationRequested) return;

                var currentKeys = _detectedModems.Keys.ToList();
                foreach (var key in currentKeys)
                {
                    if (_cts.IsCancellationRequested) break;
                    if (!foundInstanceIds.Contains(key))
                    {
                        if (_detectedModems.TryRemove(key, out var removedInfo))
                        {
                            // Optional: Raise an event here if needed (e.g., ModemRemoved?.Invoke(this, removedInfo))
                        }
                    }
                }

                if (listChanged)
                {
                    _cachedModemList = _detectedModems.Values.ToImmutableList();
                    ModemListChanged?.Invoke(null, EventArgs.Empty);
                }
                else
                {
                    if (_cachedModemList == ImmutableList<DetectedModemHardwareInfo>.Empty && _detectedModems.Count > 0)
                    {
                        _cachedModemList = _detectedModems.Values.ToImmutableList();
                    }
                }
            }
            finally
            {
                _scanModemSemaphore.Release();
            }
        }       

        private static DetectedModemHardwareInfo ProcessModemDevice(SafeDevInst parentDevInst, string parentInstanceId, ModemTypeEnum modemType)
        {
            string atPort = null;
            string simcomAudioPort = null;
            QuectelUacInfo quectelUacInfo = null;
            Guid parentContainerId = Guid.Empty;

            var retContainerId = WindowsNative.CfgMgr32.CM_Get_DevNode_ContainerId(parentDevInst, out parentContainerId);
            if (retContainerId != CONFIGRET.CR_SUCCESS)
            {
                // Continue anyway, Simcom doesn't rely on Container ID matching for audio port
            }

            string? speakerEndpointId = null;
            string? micEndpointId = null;
            if (modemType == ModemTypeEnum.QuectelEG25 && parentContainerId != Guid.Empty)
            {
                (speakerEndpointId, micEndpointId) = FindAudioEndpointsByContainerId(parentContainerId);
                if (speakerEndpointId != null && micEndpointId != null)
                {
                    quectelUacInfo = new QuectelUacInfo
                    {
                        SpeakerDeviceId = speakerEndpointId,
                        MicrophoneDeviceId = micEndpointId
                    };
                }
            }

            var retChild = WindowsNative.CfgMgr32.CM_Get_Child(out var childDevInst, parentDevInst, 0);

            while (retChild == CONFIGRET.CR_SUCCESS)
            {
                using (SafeDevInst currentChild = childDevInst)
                {
                    var retStatus = WindowsNative.CfgMgr32.CM_Get_DevNode_Status(out var status, out var problem, currentChild, 0);
                    if (retStatus != CONFIGRET.CR_SUCCESS || (status & RequiredStatus) != RequiredStatus)
                    {
                        goto GetNextSibling;
                    }

                    var retClass = WindowsNative.CfgMgr32.CM_Get_DevNode_Registry_Property(currentChild, CM_DRP.CLASS, out _, out string deviceClass);
                    if (retClass != CONFIGRET.CR_SUCCESS || string.IsNullOrEmpty(deviceClass))
                    {
                        goto GetNextSibling;
                    }

                    // --- Process based on class ---
                    if (string.Equals(deviceClass, "Ports", StringComparison.OrdinalIgnoreCase))
                    {
                        string portName = GetPortName(currentChild);
                        if (!string.IsNullOrEmpty(portName))
                        {
                            WindowsNative.CfgMgr32.CM_Get_DevNode_Registry_Property(currentChild, CM_DRP.DEVICEDESC, out _, out string description);
                            string descLower = description?.ToLowerInvariant() ?? "";

                            if (atPort == null && descLower.Contains("at port"))
                            {
                                atPort = portName;
                            }

                            if (
                                modemType == ModemTypeEnum.Simcom7600 && simcomAudioPort == null &&
                                (descLower.Contains("audio") || (descLower.Contains($"pid_{SIMCOM_7600_PID}") || descLower.Contains($"pid_{SIMCOM_7670_PID}")))
                            )
                            {
                                simcomAudioPort = portName;
                            }
                        }
                    }
                    else if (modemType == ModemTypeEnum.QuectelEG25 && quectelUacInfo == null &&
                             (string.Equals(deviceClass, "MEDIA", StringComparison.OrdinalIgnoreCase) ||
                              HasCompatibleId(currentChild, "USB\\Class_01")))
                    {
                        var retDesc = WindowsNative.CfgMgr32.CM_Get_DevNode_Registry_Property(currentChild, CM_DRP.DEVICEDESC, out _, out string description);
                        if (retDesc == CONFIGRET.CR_SUCCESS && (description?.Contains("USB Audio", StringComparison.OrdinalIgnoreCase) ?? false))
                        {
                            WindowsNative.CfgMgr32.CM_Get_Device_ID(currentChild, out string audioInstanceId);
                            quectelUacInfo = new QuectelUacInfo
                            {
                                UsbHardwareId = audioInstanceId
                            };
                        }
                    }

                    if (modemType == ModemTypeEnum.Simcom7600 && atPort != null && simcomAudioPort != null) break;
                    if (modemType == ModemTypeEnum.QuectelEG25 && atPort != null && quectelUacInfo != null) break;

                    GetNextSibling:;
                    retChild = WindowsNative.CfgMgr32.CM_Get_Sibling(out childDevInst, currentChild, 0);
                }

                if (retChild != CONFIGRET.CR_SUCCESS) break;
            }

            // Essential requirement is the AT port.
            if (!string.IsNullOrWhiteSpace(atPort))
            {
                var result = new DetectedModemHardwareInfo
                {
                    ParentIdentifier = parentInstanceId,
                    ModemType = modemType,
                    AtPort = atPort,
                };

                if (modemType == ModemTypeEnum.Simcom7600)
                {
                    result.AudioPort = simcomAudioPort;
                }
                else if (modemType == ModemTypeEnum.QuectelEG25)
                {
                    result.UacInfo = quectelUacInfo;
                }
                return result;
            }

            return null;
        }

        // Helpers
        private static (string? speakerEndpointId, string? micEndpointId) FindAudioEndpointsByContainerId(Guid targetContainerId)
        {
            string? speakerId = null;
            string? micId = null;
            if (targetContainerId == Guid.Empty) return (null, null);

            try
            {
                var enumerator = new MMDeviceEnumerator();
                var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);

                // Convert the PKEY struct to NAudio's PropertyKey struct if they are different
                // Assuming they are compatible or using the same definition now.
                // If not, create an NAudio PropertyKey instance:
                var nAudioPKey = new PropertyKey(
                    WindowsNative.CfgMgr32.DEVPKEY_Device_ContainerId.fmtid,
                    (int)WindowsNative.CfgMgr32.DEVPKEY_Device_ContainerId.pid // NAudio uses int for pid
                );


                foreach (var endpoint in endpoints)
                {
                    PropertyStoreProperty? property = null; // Make nullable
                    try
                    {
                        // Use the indexer to get the property, check for null
                        property = endpoint.Properties[nAudioPKey]; // Use NAudio PropertyKey
                        if (property != null && property.Value is Guid currentContainerId)
                        {
                            if (currentContainerId == targetContainerId)
                            {
                                // Match found! Check data flow.
                                if (endpoint.DataFlow == DataFlow.Render && speakerId == null) // Speaker endpoint
                                {
                                    speakerId = endpoint.ID;
                                }
                                else if (endpoint.DataFlow == DataFlow.Capture && micId == null) // Microphone endpoint
                                {
                                    micId = endpoint.ID;
                                }

                                if (speakerId != null && micId != null) break; // Stop searching if both found
                            }
                        }
                    }
                    catch (Exception ex) { Console.WriteLine($"Error reading properties for endpoint {endpoint.ID}: {ex.Message}"); }
                    finally { endpoint.Dispose(); }
                }
            }
            catch (Exception ex) { Console.WriteLine($"Error enumerating audio endpoints: {ex.Message}"); }

            return (speakerId, micId);
        }
        private static string GetPortName(SafeDevInst devInst)
        {
            SafeRegistryHandle regKey = null;
            SafeRegistryHandle paramsKey = null;
            try
            {
                var retKey = WindowsNative.CfgMgr32.CM_Open_DevNode_Key(devInst,
                    WindowsNative.Kernel32.REGSAM.KEY_READ,
                    0,
                    WindowsNative.CfgMgr32.RegDisposition.OpenExisting,
                    out regKey,
                    0);

                if (retKey == CONFIGRET.CR_SUCCESS && regKey != null && !regKey.IsInvalid)
                {
                    var retParams = WindowsNative.AdvApi32.RegOpenKeyEx(regKey, "Device Parameters", 0, WindowsNative.Kernel32.REGSAM.KEY_READ, out paramsKey);
                    if (retParams == WindowsNative.WinError.ERROR_SUCCESS && paramsKey != null && !paramsKey.IsInvalid)
                    {
                        string portName = ReadPortNameValue(paramsKey);
                        if (portName != null) return portName;
                    }

                    string portNameMain = ReadPortNameValue(regKey);
                    if (portNameMain != null) return portNameMain;
                }

                regKey?.Dispose();
                paramsKey?.Dispose();
                paramsKey = null;

                retKey = WindowsNative.CfgMgr32.CM_Open_DevNode_Key(devInst,
                     WindowsNative.Kernel32.REGSAM.KEY_READ, 0,
                     WindowsNative.CfgMgr32.RegDisposition.OpenExisting,
                     out regKey,
                     WindowsNative.CfgMgr32.CM_OPEN_DEVNODE_KEY_FLAG.CM_OPEN_DEVNODE_KEY_DEVICE);

                if (retKey == CONFIGRET.CR_SUCCESS && regKey != null && !regKey.IsInvalid)
                {
                    return ReadPortNameValue(regKey);
                }

                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception getting PortName: {ex.Message}");
                return null;
            }
            finally
            {
                regKey?.Dispose();
                paramsKey?.Dispose();
            }
        }
        private static string ReadPortNameValue(SafeRegistryHandle keyHandle)
        {
            try
            {
                int bufferSize = 64;
                StringBuilder valueBuffer = new StringBuilder(bufferSize);
                int actualSize = bufferSize;

                int regRet = WindowsNative.AdvApi32.RegQueryValueEx(
                    keyHandle,
                    "PortName",
                    0,
                    out RegistryValueKind valueKind,
                    valueBuffer,
                    ref actualSize);

                if (regRet == WindowsNative.WinError.ERROR_SUCCESS && valueKind == RegistryValueKind.String)
                {
                    return valueBuffer.ToString();
                }

            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception reading PortName value: {ex.Message}");
            }
            return null;
        }
        private static bool HasCompatibleId(SafeDevInst devInst, string idToFind)
        {
            var retIds = WindowsNative.CfgMgr32.CM_Get_DevNode_Registry_Property(devInst, CM_DRP.COMPATIBLEIDS, out _, out string[] compatibleIds);
            if (retIds == CONFIGRET.CR_SUCCESS && compatibleIds != null)
            {
                return compatibleIds.Any(id => id.Equals(idToFind, StringComparison.OrdinalIgnoreCase));
            }
            return false;
        }
        private static bool AreModemsEqual(DetectedModemHardwareInfo m1, DetectedModemHardwareInfo m2)
        {
            if (ReferenceEquals(m1, m2)) return true;
            if (m1 == null || m2 == null) return false;

            return m1.ParentIdentifier == m2.ParentIdentifier &&
                   m1.ModemType == m2.ModemType &&
                   m1.AtPort == m2.AtPort &&
                   m1.AudioPort == m2.AudioPort &&
                   AreUacInfoEqual(m1.UacInfo, m2.UacInfo);
        }
        private static bool AreUacInfoEqual(QuectelUacInfo u1, QuectelUacInfo u2)
        {
            return false;
            if (ReferenceEquals(u1, u2)) return true;
            if (u1 == null && u2 == null) return true;
            if (u1 == null || u2 == null) return false;
            //return u1.UsbDeviceId == u2.UsbDeviceId &&
             //      u1.SoundCardNameHint == u2.SoundCardNameHint;
        }

        // Device Notification Setup
        private static void RegisterForDeviceNotifications()
        {
            if (_notificationHandle != null && !_notificationHandle.IsInvalid)
            {
                return;
            }

            // Ensure delegate is stored
            if (_cmNotifyCallbackDelegate == null)
            {
                throw new InvalidOperationException("Callback delegate not initialized before registration.");
            }

            // Prepare filter struct
            CM_NOTIFY_FILTER filter = new CM_NOTIFY_FILTER();
            filter.cbSize = (uint)Marshal.SizeOf(typeof(CM_NOTIFY_FILTER));
            filter.FilterType = WindowsNative.CfgMgr32.CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE;
            filter.Flags = WindowsNative.CfgMgr32.CM_NOTIFY_FILTER_FLAG.NONE;
            filter.Reserved = 0;
            filter.ClassGuid = GUID_DEVINTERFACE_USB_DEVICE;

            // Call CM_Register_Notification
            var ret = WindowsNative.CfgMgr32.CM_Register_Notification(
                ref filter,
                IntPtr.Zero,
                _cmNotifyCallbackDelegate,
                out _notificationHandle);

            if (ret != CONFIGRET.CR_SUCCESS || _notificationHandle == null || _notificationHandle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                _notificationHandle?.Dispose();
                _notificationHandle = null;
                throw new Win32Exception(error, $"CM_Register_Notification failed: {ret}, Win32Error: {error}");
            }
        }
        private static void UnregisterDeviceNotifications()
        {
            if (_notificationHandle != null && !_notificationHandle.IsInvalid)
            {
                _notificationHandle.Dispose();
                _notificationHandle = null;
            }
        }
        private static uint HandleCmDeviceChangeCallback(
            IntPtr hNotify,
            IntPtr context,
            CM_NOTIFY_ACTION action,
            IntPtr eventDataPtr,
            uint eventDataSize)
        {
            if (_cts.IsCancellationRequested) return (uint)WindowsNative.WinError.ERROR_SUCCESS;

            bool isArrival = action == CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL;
            bool isRemoval = action == CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL;

            if (!isArrival && !isRemoval)
            {
                return (uint)WindowsNative.WinError.ERROR_SUCCESS;
            }

            string devicePath = string.Empty;
            try
            {
                if (eventDataPtr != IntPtr.Zero && eventDataSize >= Marshal.SizeOf(typeof(CM_NOTIFY_EVENT_DATA)))
                {
                    var filterType = (WindowsNative.CfgMgr32.CM_NOTIFY_FILTER_TYPE)Marshal.ReadInt32(eventDataPtr, 0);
                    if (filterType == WindowsNative.CfgMgr32.CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE)
                    {
                        int linkOffset = sizeof(uint) + sizeof(uint) + Marshal.SizeOf(typeof(Guid));
                        IntPtr linkPtr = IntPtr.Add(eventDataPtr, linkOffset);
                        devicePath = Marshal.PtrToStringUni(linkPtr);
                    }
                    else
                    {
                        return (uint)WindowsNative.WinError.ERROR_SUCCESS;
                    }
                }
                else
                {
                    return (uint)WindowsNative.WinError.ERROR_SUCCESS;
                }


                if (string.IsNullOrEmpty(devicePath))
                {
                    return (uint)WindowsNative.WinError.ERROR_SUCCESS;
                }

                bool isRelevantModem =
                    devicePath.Contains($"VID_{SIMCOM_VID}&PID_{SIMCOM_7600_PID}", StringComparison.OrdinalIgnoreCase) ||
                    devicePath.Contains($"VID_{SIMCOM_VID}&PID_{SIMCOM_7670_PID}", StringComparison.OrdinalIgnoreCase) ||
                    devicePath.Contains($"VID_{QUECTEL_VID}&PID_{QUECTEL_EG25_PID}", StringComparison.OrdinalIgnoreCase);

                if (isRelevantModem)
                {
                    _ = Task.Run(() =>
                    {
                        Thread.Sleep(1000);

                        if (isArrival)
                        {
                            ScanForModems();
                        }
                        else if (isRemoval)
                        {
                            var convertedDevicePath = devicePath.Substring(4).Replace("#", "\\");
                            var splitDevicePath = convertedDevicePath.Split("\\");
                            // combine only the first 3
                            convertedDevicePath = $"{splitDevicePath[0]}\\{splitDevicePath[1]}\\{splitDevicePath[2]}";

                            _detectedModems.TryRemove(convertedDevicePath, out _);

                            var cachedIndex = _cachedModemList.FindIndex(m => m.ParentIdentifier == convertedDevicePath);
                            if (cachedIndex != -1)
                            {
                                _cachedModemList = _cachedModemList.RemoveAt(cachedIndex);
                            }
                        }
                    });
                }

            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error processing CM notification callback: {ex}");
            }

            return (uint)WindowsNative.WinError.ERROR_SUCCESS;
        }
    }
}