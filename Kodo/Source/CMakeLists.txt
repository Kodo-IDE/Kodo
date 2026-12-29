# Licensed under GPL-v3.0

cmake_minimum_required(VERSION 3.21)
project(Kodo VERSION 3.0.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

find_package(Slint 1.19 QUIET)
if (NOT Slint_FOUND)
    message(STATUS "Slint not found, fetching it with FetchContent (this takes a while the first time)")
    include(FetchContent)
    FetchContent_Declare(
        Slint
        GIT_REPOSITORY https://github.com/slint-ui/slint.git
        GIT_TAG release/1
        GIT_SHALLOW TRUE
        SOURCE_SUBDIR api/cpp
    )
    FetchContent_MakeAvailable(Slint)
endif()

add_executable(kodo
    MainWindow.cpp
    UI/Sidebar.cpp
    UI/EditorView.cpp
    UI/StatusBar.cpp
    UI/Settings.cpp
    UI/Explorer.cpp
    UI/Compiler.cpp
    Services/HomeData.cpp
    Services/Settings.cpp
    Services/Welcome.cpp
    Services/Project.cpp
    Services/Process.cpp
    Files/Files.cpp
    Files/FileIcons.cpp
    Files/Explorer.cpp
    Files/ExplorerOps.cpp
    Infrastructure/Paths.cpp
    Infrastructure/Shell.cpp
    Services/FileSearch.cpp
)

slint_target_sources(kodo UI/mainwindow.slint)

target_link_libraries(kodo PRIVATE Slint::Slint)
target_include_directories(kodo PRIVATE ${CMAKE_CURRENT_SOURCE_DIR})
target_compile_definitions(kodo PRIVATE KODO_CORE)

add_custom_command(TARGET kodo POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E copy_directory ${CMAKE_CURRENT_SOURCE_DIR}/../Assets/Fonts $<TARGET_FILE_DIR:kodo>/Assets/Fonts
    COMMENT "Copying fonts next to kodo.exe"
)

if (WIN32)
    target_link_libraries(kodo PRIVATE winhttp shell32 ole32 dwmapi)

    add_custom_command(TARGET kodo POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy $<TARGET_RUNTIME_DLLS:kodo> $<TARGET_FILE_DIR:kodo>
        COMMAND_EXPAND_LISTS
    )
endif()
