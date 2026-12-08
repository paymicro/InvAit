@echo off
setlocal

rem Builds the VSIX. InvAit targets .NET Framework 4.8 against the VS SDK, and those assemblies
rem resolve through the Visual Studio installation's own targets — so this needs MSBuild.exe from
rem VsDevCmd, NOT `dotnet build` (which fails with CS0246 for Microsoft.VisualStudio.* types).
rem
rem `/restore` is part of the same invocation on purpose: the project uses PackageReference items,
rem so its NuGet graph (InvAit + Shared + ToolCore) is restored by MSBuild. Without it a machine
rem with a cold package cache fails to build, and an edited package version is silently ignored in
rem favour of whatever is already in the global cache.
rem
rem `%~dp0` instead of `..`: the script must build ITS project no matter which directory it is
rem called from. A bare `..\InvAit.csproj` resolved against the caller's working directory, so
rem running it from the repo root built the PARENT of the repository.

for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -property installationPath`) do (
    call "%%i\Common7\Tools\VsDevCmd.bat" && msbuild "%~dp0..\InvAit.csproj" /t:Rebuild /p:Configuration=Release /restore
)

pause
