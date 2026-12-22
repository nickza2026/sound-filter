@echo off
set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
call "%~1\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64 -no_logo
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /LD /D_WIN32_WINNT=0x0601 /Fo:%~2\Flac.obj Flac.c /link /out:%~2\SoundFlac.dll /implib:%~2\SoundFlac.lib /SUBSYSTEM:WINDOWS,6.01
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /LD /EHsc /D_WIN32_WINNT=0x0601 /Fo:%~2\Video.obj Video.cpp /link mfplat.lib mfreadwrite.lib mfuuid.lib ole32.lib /out:%~2\SoundVideo.dll /implib:%~2\SoundVideo.lib /SUBSYSTEM:WINDOWS,6.01
