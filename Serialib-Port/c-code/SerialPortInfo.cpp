#include "SerialPortInfo.h"

#if defined (_WIN32) || defined(_WIN64)
    #include <windows.h>
    #include <setupapi.h>
    #include <devguid.h>
    #include <cfgmgr32.h>
    #include <regex>
    #pragma comment(lib, "setupapi.lib")
    #pragma comment(lib, "cfgmgr32.lib")
#else
    #include <dirent.h>
    #include <sys/types.h>
    #include <sys/stat.h>
    #include <unistd.h>
    #include <fstream>
    #include <cstring>
    #include <libudev.h>
    #include <sstream>
    #include <map>
#endif

SerialPortInfo::SerialPortInfo() {
    refresh();
}

SerialPortInfo::~SerialPortInfo() {}

void SerialPortInfo::refresh() {
    ports.clear();
#if defined (_WIN32) || defined(_WIN64)
    enumWindowsPorts();
#else
    enumLinuxPorts();
#endif
}

std::vector<PortInfo> SerialPortInfo::enumPorts() {
    return ports;
}

#if defined (_WIN32) || defined(_WIN64)
void SerialPortInfo::enumWindowsPorts() {
    HDEVINFO hDevInfo = SetupDiGetClassDevs(&GUID_DEVCLASS_PORTS, NULL, NULL, DIGCF_PRESENT);
    
    if (hDevInfo == INVALID_HANDLE_VALUE)
        return;

    SP_DEVINFO_DATA devInfo;
    devInfo.cbSize = sizeof(SP_DEVINFO_DATA);
    
    for(DWORD i = 0; SetupDiEnumDeviceInfo(hDevInfo, i, &devInfo); i++) {
        PortInfo info;
        char buffer[256];
        DWORD bufferSize = sizeof(buffer);
        
        // Get port name
        HKEY hKey = SetupDiOpenDevRegKey(hDevInfo, &devInfo, DICS_FLAG_GLOBAL, 0, DIREG_DEV, KEY_READ);
        if (hKey != INVALID_HANDLE_VALUE) {
            RegQueryValueExA(hKey, "PortName", NULL, NULL, (LPBYTE)buffer, &bufferSize);
            RegCloseKey(hKey);
            info.port = buffer;
            
            // Only process COM ports
            if (info.port.substr(0, 3) != "COM")
                continue;
        }
        
        // Get device description
        if (SetupDiGetDeviceRegistryPropertyA(hDevInfo, &devInfo, SPDRP_DEVICEDESC,
            NULL, (PBYTE)buffer, sizeof(buffer), NULL)) {
            info.description = buffer;
        }
        
        // Get manufacturer
        if (SetupDiGetDeviceRegistryPropertyA(hDevInfo, &devInfo, SPDRP_MFG,
            NULL, (PBYTE)buffer, sizeof(buffer), NULL)) {
            info.manufacturer = buffer;
        }

        // Get parent device information
        DEVINST dnParentNode;
        char parentDeviceID[256];
        char currentDeviceID[256];

        // Get current device ID
        if (CM_Get_Device_ID(devInfo.DevInst, currentDeviceID, sizeof(currentDeviceID), 0) == CR_SUCCESS) {
            // Get parent node
            if (CM_Get_Parent(&dnParentNode, devInfo.DevInst, 0) == CR_SUCCESS) {
                // Get parent device ID
                if (CM_Get_Device_ID(dnParentNode, parentDeviceID, sizeof(parentDeviceID), 0) == CR_SUCCESS) {
                    HDEVINFO hParentDevInfo = SetupDiCreateDeviceInfoList(NULL, NULL);
                    if (hParentDevInfo != INVALID_HANDLE_VALUE) {
                        SP_DEVINFO_DATA parentDevInfo;
                        parentDevInfo.cbSize = sizeof(SP_DEVINFO_DATA);

                        if (SetupDiOpenDeviceInfo(hParentDevInfo, parentDeviceID, NULL, 0, &parentDevInfo)) {
                            // Get parent description
                            if (SetupDiGetDeviceRegistryPropertyA(hParentDevInfo, &parentDevInfo, 
                                SPDRP_DEVICEDESC, NULL, (PBYTE)buffer, sizeof(buffer), NULL)) {
                                info.parentDescription = buffer;
                            }

                            // Get parent manufacturer
                            if (SetupDiGetDeviceRegistryPropertyA(hParentDevInfo, &parentDevInfo, 
                                SPDRP_MFG, NULL, (PBYTE)buffer, sizeof(buffer), NULL)) {
                                info.parentManufacturer = buffer;
                            }

                            // Store parent device ID as the parent port
                            info.parentPort = parentDeviceID;
                        }
                        SetupDiDestroyDeviceInfoList(hParentDevInfo);
                    }
                }
            }
        }
        
        ports.push_back(info);
    }
    
    SetupDiDestroyDeviceInfoList(hDevInfo);
}
#else
void SerialPortInfo::enumLinuxPorts() {
    struct udev* udev = udev_new();
    if (!udev) {
        return;
    }

    // First pass: collect all TTY devices and their information
    struct udev_enumerate* tty_enumerate = udev_enumerate_new(udev);
    if (tty_enumerate) {
        udev_enumerate_add_match_subsystem(tty_enumerate, "tty");
        udev_enumerate_scan_devices(tty_enumerate);
        
        struct udev_list_entry* tty_devices = udev_enumerate_get_list_entry(tty_enumerate);
        struct udev_list_entry* tty_dev_list_entry;

        udev_list_entry_foreach(tty_dev_list_entry, tty_devices) {
            const char* path = udev_list_entry_get_name(tty_dev_list_entry);
            struct udev_device* tty_dev = udev_device_new_from_syspath(udev, path);
            
            if (tty_dev) {
                const char* devnode = udev_device_get_devnode(tty_dev);
                if (devnode) {
                    PortInfo portInfo;
                    portInfo.port = devnode;

                    // Get device information
                    const char* driver = udev_device_get_driver(tty_dev);
                    if (driver) {
                        portInfo.description = driver;
                    }

                    // Try to find USB parent
                    struct udev_device* usb_interface = udev_device_get_parent_with_subsystem_devtype(
                        tty_dev, "usb", "usb_interface");
                        
                    if (usb_interface) {
                        struct udev_device* usb_device = udev_device_get_parent_with_subsystem_devtype(
                            usb_interface, "usb", "usb_device");
                            
                        if (usb_device) {
                            portInfo.parentManufacturer = udev_device_get_sysattr_value(usb_device, "manufacturer") 
                                ? udev_device_get_sysattr_value(usb_device, "manufacturer") : "";
                            
                            portInfo.parentDescription = udev_device_get_sysattr_value(usb_device, "product")
                                ? udev_device_get_sysattr_value(usb_device, "product") : "";

                            // Try to get parent's TTY port if it exists
                            struct udev_device* parent_tty = udev_device_get_parent_with_subsystem_devtype(
                                usb_device, "tty", NULL);
                            if (parent_tty) {
                                const char* parent_devnode = udev_device_get_devnode(parent_tty);
                                if (parent_devnode) {
                                    portInfo.parentPort = parent_devnode;
                                }
                            }
                        }
                    }

                    ports.push_back(portInfo);
                }
                udev_device_unref(tty_dev);
            }
        }
        udev_enumerate_unref(tty_enumerate);
    }

    udev_unref(udev);
}
#endif

// C wrapper implementation
extern "C" {
    SERIALIB_API void* CreatePortEnumerator() {
        return new SerialPortInfo();
    }

    SERIALIB_API void DestroyPortEnumerator(void* handle) {
        delete static_cast<SerialPortInfo*>(handle);
    }

    SERIALIB_API int GetPortsCount(void* handle) {
        return static_cast<int>(static_cast<SerialPortInfo*>(handle)->enumPorts().size());
    }

    SERIALIB_API bool GetPortInfo(void* handle, int index, char* port, char* description, 
                                 char* manufacturer, char* parentDescription, 
                                 char* parentManufacturer, char* parentPort, int bufferSize) {
        auto ports = static_cast<SerialPortInfo*>(handle)->enumPorts();
        if (index < 0 || index >= static_cast<int>(ports.size()))
            return false;

        strncpy(port, ports[index].port.c_str(), bufferSize - 1);
        strncpy(description, ports[index].description.c_str(), bufferSize - 1);
        strncpy(manufacturer, ports[index].manufacturer.c_str(), bufferSize - 1);
        strncpy(parentDescription, ports[index].parentDescription.c_str(), bufferSize - 1);
        strncpy(parentManufacturer, ports[index].parentManufacturer.c_str(), bufferSize - 1);
        strncpy(parentPort, ports[index].parentPort.c_str(), bufferSize - 1);
        
        return true;
    }

    SERIALIB_API void RefreshPorts(void* handle) {
        static_cast<SerialPortInfo*>(handle)->refresh();
    }
}