// FileHubHook (from Springboard's SpringboardHook): the part of FileHub that runs inside the shell's explorer.exe.
// FileHub.exe loads it (Injector in Platform\ExplorerHelper.cs). It connects back over a named pipe,
// reports in, and unloads itself as soon as FileHub closes the pipe (Quit, crash or update),
// so Explorer never keeps a DLL with nothing driving it.
#include <windows.h>
#include <stdio.h>
#include "detours/detours.h"

#ifndef FH_VERSION
#define FH_VERSION "dev"
#endif

static HMODULE g_self;

static void WindowsBuild(char* out, size_t size)
{
    const wchar_t* key = L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion";
    wchar_t build[16] = L"?";
    DWORD ubr = 0, len = sizeof build, ulen = sizeof ubr;
    RegGetValueW(HKEY_LOCAL_MACHINE, key, L"CurrentBuildNumber", RRF_RT_REG_SZ, nullptr, build, &len);
    RegGetValueW(HKEY_LOCAL_MACHINE, key, L"UBR", RRF_RT_REG_DWORD, nullptr, &ubr, &ulen);
    sprintf_s(out, size, "%ls.%lu", build, ubr);
}

static DWORD WINAPI Worker(LPVOID)
{
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    wchar_t name[64];
    swprintf_s(name, L"\\\\.\\pipe\\FileHub-Hook-%lu", session);

    // FileHub opens the pipe before loading us, but give it a few seconds in case it's between connections.
    HANDLE pipe = INVALID_HANDLE_VALUE;
    for (int i = 0; i < 50 && pipe == INVALID_HANDLE_VALUE; i++)
    {
        pipe = CreateFileW(name, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) { if (GetLastError() == ERROR_PIPE_BUSY) WaitNamedPipeW(name, 100); else Sleep(100); }
    }

    if (pipe != INVALID_HANDLE_VALUE)
    {
        // An empty Detours transaction: proves the hooking engine runs inside Explorer. Stage 2 attaches hooks here,
        // and must detach them (another transaction) before the FreeLibraryAndExitThread below.
        LONG detours = DetourTransactionBegin();
        if (detours == NO_ERROR) detours = DetourTransactionCommit();

        char build[32], msg[256];
        WindowsBuild(build, sizeof build);
        int n = sprintf_s(msg, "hello version=%s pid=%lu windows=%s detours=%ld\n", FH_VERSION, GetCurrentProcessId(), build, detours);
        DWORD written;
        WriteFile(pipe, msg, n, &written, nullptr);

        // Nothing comes the other way yet: this read just blocks until FileHub closes its end.
        char buf[256];
        DWORD got;
        while (ReadFile(pipe, buf, sizeof buf, &got, nullptr)) {}
        CloseHandle(pipe);
    }
    FreeLibraryAndExitThread(g_self, 0);
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_self = module;
        DisableThreadLibraryCalls(module);
        HANDLE thread = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
        if (!thread) return FALSE;
        CloseHandle(thread);
    }
    return TRUE;
}
