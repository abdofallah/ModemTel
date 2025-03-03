// serialib_wrapper.cpp
#define SERIALIB_EXPORTS
#include "serialib_wrapper.h"
#include "serialib.h"

extern "C" {
    SERIALIB_API void* CreateSerialLib() {
        return new serialib();
    }

    SERIALIB_API void DestroySerialLib(void* handle) {
        delete static_cast<serialib*>(handle);
    }

    SERIALIB_API char OpenDevice(void* handle, const char* device, unsigned int bauds) {
        return static_cast<serialib*>(handle)->openDevice(device, bauds);
    }

    SERIALIB_API bool IsDeviceOpen(void* handle) {
        return static_cast<serialib*>(handle)->isDeviceOpen();
    }

    SERIALIB_API void CloseDevice(void* handle) {
        static_cast<serialib*>(handle)->closeDevice();
    }

    SERIALIB_API int WriteString(void* handle, const char* text) {
        return static_cast<serialib*>(handle)->writeString(text);
    }

    SERIALIB_API int ReadString(void* handle, char* receivedString, char finalChar, unsigned int maxNbBytes, unsigned int timeOut_ms) {
        return static_cast<serialib*>(handle)->readString(receivedString, finalChar, maxNbBytes, timeOut_ms);
    }

    SERIALIB_API int WriteBytes(void* handle, const void* buffer, unsigned int nbBytes, unsigned int timeOut_ms) {
        return static_cast<serialib*>(handle)->writeBytes(buffer, nbBytes, timeOut_ms);
    }

    SERIALIB_API int ReadBytes(void* handle, void* buffer, unsigned int maxNbBytes, unsigned int timeOut_ms) {
        return static_cast<serialib*>(handle)->readBytes(buffer, maxNbBytes, timeOut_ms);
    }

    SERIALIB_API bool FlushReceiver(void* handle) {
        return static_cast<serialib*>(handle)->flushReceiver();
    }
}