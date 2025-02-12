// SerialPortInfo.h
#pragma once

#ifdef SERIALIB_EXPORTS
#define SERIALIB_API __declspec(dllexport)
#else
#define SERIALIB_API __declspec(dllimport)
#endif

#include <string>
#include <vector>

struct PortInfo {
    std::string port;
    std::string description;
    std::string manufacturer;
    std::string hardwareID;
};

extern "C" {
    SERIALIB_API void* CreatePortEnumerator();
    SERIALIB_API void DestroyPortEnumerator(void* handle);
    SERIALIB_API int GetPortsCount(void* handle);
    SERIALIB_API bool GetPortInfo(void* handle, int index, char* port, char* description, char* manufacturer, char* hardwareID, int bufferSize);
    SERIALIB_API void RefreshPorts(void* handle);
}

class SerialPortInfo {
public:
    SerialPortInfo();
    ~SerialPortInfo();
    
    std::vector<PortInfo> enumPorts();
    void refresh();

private:
    std::vector<PortInfo> ports;
    
#if defined (_WIN32) || defined(_WIN64)
    void enumWindowsPorts();
#else
    void enumLinuxPorts();
#endif
};