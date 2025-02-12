cmake_minimum_required(VERSION 3.10)
project(serialib)

# Set C++ standard
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Create the shared library
add_library(serialib SHARED
    serialib.cpp
    serialib_wrapper.cpp
    SerialPortInfo.cpp
)

# Set Windows-specific properties
if(WIN32)
    target_compile_definitions(serialib PRIVATE SERIALIB_EXPORTS)
    # Add setupapi library for Windows
    target_link_libraries(serialib setupapi)
endif()