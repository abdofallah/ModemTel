cmake_minimum_required(VERSION 3.10)
project(serialib)

# Set C++ standard
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Static link runtime libraries
if(MSVC)
    set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
else()
    set(CMAKE_CXX_FLAGS "${CMAKE_CXX_FLAGS} -static-libgcc -static-libstdc++")
endif()

# Set visibility
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN YES)

# Output directories
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/bin)
set(CMAKE_LIBRARY_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/lib)
set(CMAKE_ARCHIVE_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/lib)

# List all source files
set(SOURCES
    ${CMAKE_CURRENT_SOURCE_DIR}/serialib.cpp
    ${CMAKE_CURRENT_SOURCE_DIR}/serialib_wrapper.cpp
    ${CMAKE_CURRENT_SOURCE_DIR}/SerialPortInfo.cpp
)

# Create the shared library
add_library(serialib SHARED ${SOURCES})

if(WIN32)
    # Windows-specific settings
    target_compile_definitions(serialib 
        PRIVATE 
        SERIALIB_EXPORTS 
        WIN32_LEAN_AND_MEAN 
        NOMINMAX
    )
    
    target_link_libraries(serialib PRIVATE
        setupapi
        winmm
        version
        imm32
    )
else()
    # Linux-specific settings
    target_compile_options(serialib PRIVATE -fvisibility=hidden)
    
    # Find and link against udev
    find_package(PkgConfig REQUIRED)
    pkg_check_modules(UDEV REQUIRED libudev)
    target_link_libraries(serialib PRIVATE ${UDEV_LIBRARIES})
endif()

# Add include directories
target_include_directories(serialib
    PUBLIC 
        ${CMAKE_CURRENT_SOURCE_DIR}
    PRIVATE
        $<$<NOT:$<BOOL:${WIN32}>>:${UDEV_INCLUDE_DIRS}>
)