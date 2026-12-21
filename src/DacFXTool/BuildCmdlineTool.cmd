
dotnet publish -o bin\Release\net8.0\x64\publish -f net8.0 -c Release  --no-self-contained

if errorlevel 1 exit /b 1

rd bin\Release\net8.0\x64\publish\runtimes\linux /Q /S
rd bin\Release\net8.0\x64\publish\runtimes\unix /Q /S
rd bin\Release\net8.0\x64\publish\runtimes\win-arm /Q /S
rd bin\Release\net8.0\x64\publish\runtimes\win-x86 /Q /S

rd bin\Release\net8.0\x64\publish\cs /Q /S
rd bin\Release\net8.0\x64\publish\de /Q /S
rd bin\Release\net8.0\x64\publish\es /Q /S
rd bin\Release\net8.0\x64\publish\fr /Q /S
rd bin\Release\net8.0\x64\publish\it /Q /S
rd bin\Release\net8.0\x64\publish\ja /Q /S
rd bin\Release\net8.0\x64\publish\ko /Q /S
rd bin\Release\net8.0\x64\publish\pl /Q /S
rd bin\Release\net8.0\x64\publish\pt-BR /Q /S
rd bin\Release\net8.0\x64\publish\ru /Q /S
rd bin\Release\net8.0\x64\publish\tr /Q /S
rd bin\Release\net8.0\x64\publish\zh-Hans /Q /S
rd bin\Release\net8.0\x64\publish\zh-Hant /Q /S

if exist dacfxtool.exe.zip del dacfxtool.exe.zip
"C:\Program Files\7-Zip\7z.exe" -mm=Deflate -mfb=258 -mpass=15 a dacfxtool.exe.zip .\bin\Release\net8.0\x64\publish\*
if errorlevel 1 exit /b 1

move /Y dacfxtool.exe.zip ..\lib\
if errorlevel 1 exit /b 1

exit /b 0
