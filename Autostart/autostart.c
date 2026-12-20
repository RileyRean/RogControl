/*
 * RogControl.Autostart.exe - native start stub for the logon task.
 *
 * Why it exists
 * -------------
 * The autostart task (Services/StartupService.cs) runs at logon with RunLevel HighestAvailable, so it starts elevated
 * without a UAC prompt. If it started RogControl.exe (the .NET Framework 4.8 starter) directly, the CLR would read
 * profiler and configuration variables such as COR_ENABLE_PROFILING / COR_PROFILER / COR_PROFILER_PATH and COMPlus_*
 * from the environment before Main runs. A normal, unelevated user can set those in HKCU\Environment, and they end up in
 * the task's environment, so the CLR would load that user's DLL into an elevated process: a UAC bypass.
 *
 * This program contains no CLR. It removes every variable whose name starts (case-insensitive) with COR_, COMPlus_,
 * DOTNET_ or CORECLR_ from its own environment, builds a clean environment block, and starts RogControl.exe from its
 * own folder (never through PATH) with that block, passing its own arguments through unchanged.
 *
 * Kept deliberately small: only kernel32 imports (a KnownDLL, so no DLL can be planted next to it), no CRT calls.
 * The release builds it with MSVC (cl /O1 /MT /W4 /DUNICODE /D_UNICODE, see .github/workflows/release.yml).
 *
 * Exit codes: 0 started, 2 RogControl.exe missing next to this file, 3 own path not readable,
 *             4 environment could not be read or built, 5 CreateProcessW failed (the error is not shown: nobody is
 *             watching a logon task; Task Scheduler keeps the exit code in its history).
 */
#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0A00 /* SetDefaultDllDirectories (Windows 8+; KB2533623 on 7) */
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#define EXIT_OK 0
#define EXIT_NO_TARGET 2
#define EXIT_NO_SELF 3
#define EXIT_ENV 4
#define EXIT_START 5

/* Longest path Windows accepts with the \\?\ prefix; GetModuleFileNameW never returns more. */
#define MAX_LONG_PATH 32768

static const wchar_t *const BlockedPrefixes[] = { L"COR_", L"COMPlus_", L"DOTNET_", L"CORECLR_" };

static wchar_t AsciiUpper(wchar_t c)
{
    return (c >= L'a' && c <= L'z') ? (wchar_t)(c - L'a' + L'A') : c;
}

/* True when the entry "NAME=value" (or just a name) starts with one of the blocked prefixes, ASCII case-insensitive. */
static BOOL IsBlocked(const wchar_t *entry)
{
    int p;
    for (p = 0; p < (int)(sizeof(BlockedPrefixes) / sizeof(BlockedPrefixes[0])); p++)
    {
        const wchar_t *pre = BlockedPrefixes[p];
        const wchar_t *e = entry;
        while (*pre && *e && AsciiUpper(*pre) == AsciiUpper(*e)) { pre++; e++; }
        if (*pre == L'\0') return TRUE;
    }
    return FALSE;
}

static void *Alloc(SIZE_T bytes)
{
    return HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, bytes);
}

static void Free(void *p)
{
    if (p) HeapFree(GetProcessHeap(), 0, p);
}

static void CopyChars(wchar_t *dst, const wchar_t *src, SIZE_T n)
{
    SIZE_T i;
    for (i = 0; i < n; i++) dst[i] = src[i];
}

/* Deletes every blocked variable from this process, so nothing started from here (or by Windows on our behalf) sees it. */
static BOOL RemoveBlockedFromProcess(void)
{
    /* Each deletion changes the block, so read it again after every removal until a pass finds nothing. The pass limit
       only guards against a variable that cannot be deleted (it fails closed: the caller does not start anything). */
    int pass;
    for (pass = 0; pass < 4096; pass++)
    {
        wchar_t *block = GetEnvironmentStringsW();
        const wchar_t *e;
        wchar_t *name = NULL;
        if (!block) return FALSE;
        for (e = block; *e; e += lstrlenW(e) + 1)
        {
            /* Entries like "=C:=C:\dir" start with '='; their name ends at the second '='. They are never blocked. */
            const wchar_t *eq;
            SIZE_T len;
            if (!IsBlocked(e)) continue;
            for (eq = e; *eq && *eq != L'='; eq++) { }
            len = (SIZE_T)(eq - e);
            name = (wchar_t *)Alloc((len + 1) * sizeof(wchar_t));
            if (name) CopyChars(name, e, len);
            break;
        }
        FreeEnvironmentStringsW(block);
        if (!name) return TRUE;
        if (!SetEnvironmentVariableW(name, NULL)) { Free(name); return FALSE; }
        Free(name);
    }
    return FALSE;
}

/* A copy of this process's environment block without blocked entries (a second, independent filter). Free with Free. */
static wchar_t *BuildCleanBlock(void)
{
    wchar_t *src = GetEnvironmentStringsW();
    const wchar_t *e;
    SIZE_T total = 0, at = 0;
    wchar_t *out;
    if (!src) return NULL;
    for (e = src; *e; e += lstrlenW(e) + 1) total += (SIZE_T)lstrlenW(e) + 1;
    /* +2: the final terminating null, and room for an empty block's "\0\0". The original order (sorted) is kept. */
    out = (wchar_t *)Alloc((total + 2) * sizeof(wchar_t));
    if (!out) { FreeEnvironmentStringsW(src); return NULL; }
    for (e = src; *e; e += lstrlenW(e) + 1)
    {
        SIZE_T n = (SIZE_T)lstrlenW(e) + 1;
        if (IsBlocked(e)) continue;
        CopyChars(out + at, e, n);
        at += n;
    }
    if (at == 0) out[at++] = L'\0'; /* an empty block is two nulls */
    out[at] = L'\0';
    FreeEnvironmentStringsW(src);
    return out;
}

/* The arguments part of this process's command line, as Windows gave it (already quoted), without the program name.
   The program name is skipped the way the CRT does it: up to the closing quote when it starts with one, else to the first space or tab. */
static const wchar_t *ArgumentsTail(void)
{
    const wchar_t *c = GetCommandLineW();
    if (*c == L'"')
    {
        c++;
        while (*c && *c != L'"') c++;
        if (*c == L'"') c++;
    }
    else
    {
        while (*c && *c != L' ' && *c != L'\t') c++;
    }
    while (*c == L' ' || *c == L'\t') c++;
    return c;
}

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE hPrev, PWSTR cmdLine, int show)
{
    wchar_t *self = NULL, *target = NULL, *dir = NULL, *cmd = NULL, *env = NULL;
    const wchar_t *tail;
    DWORD n, attr;
    SIZE_T dirLen, targetLen, tailLen, i;
    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    int rc = EXIT_OK;
    (void)hInstance; (void)hPrev; (void)cmdLine; (void)show;

    /* First of all: any DLL loaded later (also delay-loaded by Windows itself) comes from System32 only, never from this
       program's folder, the current directory or PATH. */
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    SetDllDirectoryW(L"");
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX);

    if (!RemoveBlockedFromProcess()) return EXIT_ENV;
    env = BuildCleanBlock();
    if (!env) return EXIT_ENV;

    /* Own full path; the buffer is the longest path Windows can return, so truncation means failure. */
    self = (wchar_t *)Alloc(MAX_LONG_PATH * sizeof(wchar_t));
    if (!self) { rc = EXIT_NO_SELF; goto done; }
    n = GetModuleFileNameW(NULL, self, MAX_LONG_PATH);
    if (n == 0 || n >= MAX_LONG_PATH) { rc = EXIT_NO_SELF; goto done; }

    /* Folder = everything before the last backslash (the path is always absolute). */
    dirLen = n;
    while (dirLen > 0 && self[dirLen - 1] != L'\\') dirLen--;
    if (dirLen == 0) { rc = EXIT_NO_SELF; goto done; }

    dir = (wchar_t *)Alloc((dirLen + 1) * sizeof(wchar_t));
    targetLen = dirLen + 14; /* "RogControl.exe" */
    target = (wchar_t *)Alloc((targetLen + 1) * sizeof(wchar_t));
    if (!dir || !target) { rc = EXIT_NO_SELF; goto done; }
    CopyChars(dir, self, dirLen); /* keeps the trailing backslash: "C:\" stays a valid root */
    CopyChars(target, self, dirLen);
    CopyChars(target + dirLen, L"RogControl.exe", 14);

    /* Only RogControl.exe in this folder, an ordinary file. No PATH or App Paths search, no fallback. */
    attr = GetFileAttributesW(target);
    if (attr == INVALID_FILE_ATTRIBUTES || (attr & FILE_ATTRIBUTE_DIRECTORY) || (attr & FILE_ATTRIBUTE_REPARSE_POINT))
    {
        rc = EXIT_NO_TARGET;
        goto done;
    }

    /* Command line: "<target>" <our arguments as given>. A Windows path cannot contain '"', so the quoting is exact. */
    tail = ArgumentsTail();
    tailLen = (SIZE_T)lstrlenW(tail);
    cmd = (wchar_t *)Alloc((targetLen + tailLen + 4) * sizeof(wchar_t));
    if (!cmd) { rc = EXIT_START; goto done; }
    i = 0;
    cmd[i++] = L'"';
    CopyChars(cmd + i, target, targetLen); i += targetLen;
    cmd[i++] = L'"';
    if (tailLen > 0)
    {
        cmd[i++] = L' ';
        CopyChars(cmd + i, tail, tailLen); i += tailLen;
    }
    cmd[i] = L'\0';

    ZeroMemory(&si, sizeof(si));
    si.cb = sizeof(si);
    ZeroMemory(&pi, sizeof(pi));
    /* Explicit application name (no search), clean environment, working directory = program folder (a logon task
       otherwise starts in System32). No handles are inherited. */
    if (!CreateProcessW(target, cmd, NULL, NULL, FALSE, CREATE_UNICODE_ENVIRONMENT, env, dir, &si, &pi))
    {
        rc = EXIT_START;
        goto done;
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);

done:
    Free(cmd);
    Free(target);
    Free(dir);
    Free(self);
    Free(env);
    return rc;
}
