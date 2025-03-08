// serialib_wrapper.h
#pragma once

#if defined(_WIN32) || defined(_WIN64)
    #ifdef SERIALIB_EXPORTS
        #define SERIALIB_API __declspec(dllexport)
    #else
        #define SERIALIB_API __declspec(dllimport)
    #endif
#else
    #define SERIALIB_API __attribute__((visibility("default")))
#endif

extern "C" {
    SERIALIB_API void* CreateSerialLib();
    SERIALIB_API void DestroySerialLib(void* handle);
    SERIALIB_API char OpenDevice(void* handle, const char* device, unsigned int bauds);
    SERIALIB_API bool IsDeviceOpen(void* handle);
    SERIALIB_API void CloseDevice(void* handle);
    SERIALIB_API int WriteString(void* handle, const char* text);
    SERIALIB_API int ReadString(void* handle, char* receivedString, char finalChar, unsigned int maxNbBytes, unsigned int timeOut_ms);
    SERIALIB_API int WriteBytes(void* handle, const void* buffer, unsigned int nbBytes, unsigned int timeOut_ms);
    SERIALIB_API int ReadBytes(void* handle, void* buffer, unsigned int maxNbBytes, unsigned int timeOut_ms);
    SERIALIB_API bool FlushReceiver(void* handle);
}