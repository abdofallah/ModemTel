// SerialPortInfo.cpp
#include "SerialPortInfo.h"

#if defined (_WIN32) || defined(_WIN64)
    #include <windows.h>
    #include <setupapi.h>
    #include <devguid.h>
    #include <regex>
    #pragma comment(lib, "setupapi.lib")
#else
    #include <dirent.h>
    #include <sys/types.h>
    #include <sys/stat.h>
    #include <unistd.h>
    #include <fstream>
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
        
        // Get hardware ID
        if (SetupDiGetDeviceRegistryPropertyA(hDevInfo, &devInfo, SPDRP_HARDWAREID,
            NULL, (PBYTE)buffer, sizeof(buffer), NULL)) {
            info.hardwareID = buffer;
        }
        
        ports.push_back(info);
    }
    
    SetupDiDestroyDeviceInfoList(hDevInfo);
}
#else
void SerialPortInfo::enumLinuxPorts() {
    const char* paths[] = {
        "/dev/ttyUSB", "/dev/ttyACM", "/dev/ttyS", "/dev/ttyAMA", "/dev/ttyXRUSB"
    };
    
    DIR *dir;
    struct dirent *ent;
    
    // Check each potential serial device directory
    dir = opendir("/dev");
    if (dir != NULL) {
        while ((ent = readdir(dir)) != NULL) {
            std::string deviceName = ent->d_name;
            bool isSerialDevice = false;
            
            // Check if the device name matches any of our patterns
            for (const char* path : paths) {
                if (deviceName.find(path + 5) == 0) { // +5 to skip "/dev/"
                    isSerialDevice = true;
                    break;
                }
            }
            
            if (isSerialDevice) {
                PortInfo info;
                info.port = "/dev/" + deviceName;
                
                // Try to get additional information from sysfs
                std::string sysfsPath = "/sys/class/tty/" + deviceName;
                
                // Get device ID
                std::ifstream deviceFile(sysfsPath + "/dev");
                if (deviceFile.is_open()) {
                    std::getline(deviceFile, info.hardwareID);
                    deviceFile.close();
                }
                
                // Get device description (if available)
                std::ifstream deviceDesc(sysfsPath + "/device/uevent");
                if (deviceDesc.is_open()) {
                    std::string line;
                    while (std::getline(deviceDesc, line)) {
                        if (line.find("DRIVER=") == 0) {
                            info.description = line.substr(7);
                            break;
                        }
                    }
                    deviceDesc.close();
                }
                
                ports.push_back(info);
            }
        }
        closedir(dir);
    }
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
                                 char* manufacturer, char* hardwareID, int bufferSize) {
        auto ports = static_cast<SerialPortInfo*>(handle)->enumPorts();
        if (index < 0 || index >= static_cast<int>(ports.size()))
            return false;

        strncpy(port, ports[index].port.c_str(), bufferSize - 1);
        strncpy(description, ports[index].description.c_str(), bufferSize - 1);
        strncpy(manufacturer, ports[index].manufacturer.c_str(), bufferSize - 1);
        strncpy(hardwareID, ports[index].hardwareID.c_str(), bufferSize - 1);
        
        return true;
    }

    SERIALIB_API void RefreshPorts(void* handle) {
        static_cast<SerialPortInfo*>(handle)->refresh();
    }
}