#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, LPWSTR lpCmdLine, int nCmdShow)
{
    wchar_t exePath[MAX_PATH];
    GetModuleFileNameW(NULL, exePath, MAX_PATH);

    // Strip filename to get portable root directory
    wchar_t* lastSlash = wcsrchr(exePath, L'\\');
    if (lastSlash) *lastSlash = L'\0';

    // Set portable environment variables so Imagenid stores ALL data inside <PortableRoot>\Data
    SetEnvironmentVariableW(L"IMAGENID_PORTABLE", L"1");
    SetEnvironmentVariableW(L"IMAGENID_PORTABLE_DIR", exePath);

    // Construct path to Runtime\Imagenid.exe
    wchar_t targetExe[MAX_PATH];
    _snwprintf_s(targetExe, MAX_PATH, _TRUNCATE, L"%s\\Runtime\\Imagenid.exe", exePath);

    if (GetFileAttributesW(targetExe) == INVALID_FILE_ATTRIBUTES)
    {
        wchar_t msg[MAX_PATH + 128];
        _snwprintf_s(msg, MAX_PATH + 128, _TRUNCATE,
            L"Could not find Imagenid runtime at:\n%s\n\nPlease keep Imagenid-Portable.exe next to the Runtime folder.",
            targetExe);
        MessageBoxW(NULL, msg, L"Imagenid Portable", MB_ICONERROR | MB_OK);
        return 1;
    }

    // Build command line forwarding any user arguments (e.g. double-clicked .imagenid file)
    wchar_t cmdLine[2048];
    if (lpCmdLine && lpCmdLine[0] != L'\0')
        _snwprintf_s(cmdLine, 2048, _TRUNCATE, L"\"%s\" %s", targetExe, lpCmdLine);
    else
        _snwprintf_s(cmdLine, 2048, _TRUNCATE, L"\"%s\"", targetExe);

    wchar_t workDir[MAX_PATH];
    _snwprintf_s(workDir, MAX_PATH, _TRUNCATE, L"%s\\Runtime", exePath);

    STARTUPINFOW si = { sizeof(si) };
    PROCESS_INFORMATION pi = { 0 };

    if (!CreateProcessW(targetExe, cmdLine, NULL, NULL, FALSE, 0, NULL, workDir, &si, &pi))
    {
        MessageBoxW(NULL, L"Failed to launch Imagenid.", L"Imagenid Portable", MB_ICONERROR | MB_OK);
        return 2;
    }

    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return 0;
}
