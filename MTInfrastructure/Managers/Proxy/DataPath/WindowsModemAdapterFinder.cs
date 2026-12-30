using Microsoft.Win32;
using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTInfrastructure.Helpers.PlatformInterop.Windows;
using System.Runtime.Versioning;
using CfgMgr32 = MTInfrastructure.Helpers.PlatformInterop.Windows.WindowsNative.CfgMgr32;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    [SupportedOSPlatform("windows")]
    public static class WindowsModemAdapterFinder
    {
        private const string ClassKey = @"SYSTEM\CurrentControlSet\Control\Class\";

        public static FunctionReturnResult<string> Find(string? modemDeviceId)
        {
            var result = new FunctionReturnResult<string>();
            if (string.IsNullOrEmpty(modemDeviceId) ||
                CfgMgr32.CM_Locate_DevNode(out var modem, modemDeviceId, CfgMgr32.CM_LOCATE_DEVINST.NORMAL) != CfgMgr32.CONFIGRET.CR_SUCCESS)
            {
                result.Code = ProxyCodes.ModemDisconnected;
                result.Message = "The modem is not connected";
                return result;
            }

            result.Code = ProxyCodes.AdapterMissing;
            result.Message = "Windows has no network adapter for this modem. Its driver may be missing";

            var found = CfgMgr32.CM_Get_Child(out var device, modem, 0);
            while (found == CfgMgr32.CONFIGRET.CR_SUCCESS)
            {
                var classResult = CfgMgr32.CM_Get_DevNode_Registry_Property(device, CfgMgr32.CM_DRP.CLASS, out _, out string deviceClass);
                if (classResult == CfgMgr32.CONFIGRET.CR_SUCCESS && string.Equals(deviceClass, "Net", StringComparison.OrdinalIgnoreCase))
                {
                    return ReadAdapter(device, result);
                }
                found = CfgMgr32.CM_Get_Sibling(out device, device, 0);
            }
            return result;
        }

        private static FunctionReturnResult<string> ReadAdapter(CfgMgr32.SafeDevInst device, FunctionReturnResult<string> result)
        {
            if (CfgMgr32.CM_Get_DevNode_Status(out var status, out _, device, 0) != CfgMgr32.CONFIGRET.CR_SUCCESS || !status.HasFlag(CfgMgr32.DN_STATUS.STARTED))
            {
                result.Code = ProxyCodes.AdapterDisabled;
                result.Message = "The modem's network adapter is disabled in Windows";
                return result;
            }

            if (CfgMgr32.CM_Get_DevNode_Registry_Property(device, CfgMgr32.CM_DRP.DRIVER, out _, out string driver) != CfgMgr32.CONFIGRET.CR_SUCCESS) return result;

            using var key = Registry.LocalMachine.OpenSubKey(ClassKey + driver);
            if (key?.GetValue("NetCfgInstanceId") is not string adapterId) return result;

            result.Success = true;
            result.Code = null;
            result.Message = null;
            result.Data = adapterId;
            return result;
        }
    }
}
